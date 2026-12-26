package com.remotedesk.android.storage

import android.content.ContentValues
import android.content.Context
import android.graphics.Bitmap
import android.os.Environment
import android.os.Handler
import android.os.HandlerThread
import android.provider.MediaStore
import android.view.PixelCopy
import android.view.SurfaceView
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import java.io.File
import java.io.FileInputStream
import java.io.FileOutputStream
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.UUID
import kotlin.coroutines.resume

data class MediaExportResult(
    val ok: Boolean,
    val displayName: String,
    val relativePath: String,
    val sizeBytes: Long = 0L,
    val contentUri: String? = null,
    val error: String? = null,
)

object MediaExportStore {
    const val MOVIES_RELATIVE_PATH: String = "Movies/RemoteDesk"
    const val PICTURES_RELATIVE_PATH: String = "Pictures/RemoteDesk"
    private const val CAPTURE_CACHE_DIR = "captures"
    private const val MAX_STALE_TEMP_AGE_MS = 24L * 60L * 60L * 1000L

    fun createTempCaptureFile(
        context: Context,
        prefix: String,
        extension: String,
    ): File {
        val dir = File(context.applicationContext.cacheDir, CAPTURE_CACHE_DIR).apply { mkdirs() }
        val stamp = SimpleDateFormat("yyyyMMdd_HHmmss", Locale.US).format(Date())
        val suffix = UUID.randomUUID().toString().substring(0, 4)
        val cleanPrefix = prefix.replace(Regex("[^A-Za-z0-9_-]"), "_").ifBlank { "RemoteDesk" }
        val cleanExt = extension.trimStart('.').lowercase(Locale.US).ifBlank { "bin" }
        return File(dir, "${cleanPrefix}_${stamp}_${suffix}.$cleanExt")
    }

    fun deleteTempCaptureQuietly(path: String?) {
        if (path.isNullOrBlank()) return
        try {
            val file = File(path)
            if (file.exists()) {
                file.delete()
            }
            val spool = File("$path.rdrec.tmp")
            if (spool.exists()) {
                spool.delete()
            }
        } catch (_: Throwable) {
        }
    }

    fun cleanupStaleTempCaptures(context: Context) {
        try {
            val dir = File(context.applicationContext.cacheDir, CAPTURE_CACHE_DIR)
            if (!dir.exists() || !dir.isDirectory) return
            val cutoff = System.currentTimeMillis() - MAX_STALE_TEMP_AGE_MS
            dir.listFiles()?.forEach { child ->
                if (child.isFile && child.lastModified() < cutoff) {
                    child.delete()
                }
            }
        } catch (_: Throwable) {
        }
    }

    suspend fun exportVideoMp4ToGallery(
        context: Context,
        tempFile: File,
        displayName: String = tempFile.name,
        deleteTempOnFinish: Boolean = true,
    ): MediaExportResult = withContext(Dispatchers.IO) {
        exportFileToMediaStore(
            context = context,
            tempFile = tempFile,
            displayName = ensureExtension(displayName, "mp4"),
            mimeType = "video/mp4",
            collection = MediaStore.Video.Media.EXTERNAL_CONTENT_URI,
            relativePath = "${Environment.DIRECTORY_MOVIES}/RemoteDesk",
            displayRelativePath = MOVIES_RELATIVE_PATH,
            deleteTempOnFinish = deleteTempOnFinish,
        )
    }

    suspend fun exportScreenshotPngToGallery(
        context: Context,
        tempFile: File,
        displayName: String = tempFile.name,
        deleteTempOnFinish: Boolean = true,
    ): MediaExportResult = withContext(Dispatchers.IO) {
        exportFileToMediaStore(
            context = context,
            tempFile = tempFile,
            displayName = ensureExtension(displayName, "png"),
            mimeType = "image/png",
            collection = MediaStore.Images.Media.EXTERNAL_CONTENT_URI,
            relativePath = "${Environment.DIRECTORY_PICTURES}/RemoteDesk",
            displayRelativePath = PICTURES_RELATIVE_PATH,
            deleteTempOnFinish = deleteTempOnFinish,
        )
    }

    /**
     * Hardware-accelerated zero-copy fallback for Android SurfaceView streams where CPU BGRA
     * readback is unavailable in native MediaCodec decoding. Captures directly from the active
     * GPU Surface into an ARGB_8888 bitmap and encodes a lossless PNG file.
     */
    suspend fun captureSurfaceViewToPng(
        surfaceView: SurfaceView,
        targetWidth: Int,
        targetHeight: Int,
        outputFile: File,
    ): Result<File> {
        val surface = surfaceView.holder.surface
        if (surface == null || !surface.isValid) {
            return Result.failure(IllegalStateException("串流画面尚未就绪，无法截图。"))
        }
        val surfaceW = surfaceView.width
        val surfaceH = surfaceView.height
        val requestedW = if (targetWidth in 64..4096) targetWidth else surfaceW
        val requestedH = if (targetHeight in 64..4096) targetHeight else surfaceH
        if (requestedW <= 0 || requestedH <= 0) {
            return Result.failure(IllegalStateException("当前画面尺寸无效，无法截图。"))
        }

        val bitmap = try {
            Bitmap.createBitmap(requestedW, requestedH, Bitmap.Config.ARGB_8888)
        } catch (oom: OutOfMemoryError) {
            if (surfaceW > 0 && surfaceH > 0 && (surfaceW != requestedW || surfaceH != requestedH)) {
                Bitmap.createBitmap(surfaceW, surfaceH, Bitmap.Config.ARGB_8888)
            } else {
                return Result.failure(IllegalStateException("内存不足，无法创建截图缓冲。"))
            }
        }

        val copyThread = HandlerThread("RemoteDeskPixelCopy").apply { start() }
        val copyResult = try {
            suspendCancellableCoroutine<Int> { cont ->
                val handler = Handler(copyThread.looper)
                try {
                    PixelCopy.request(
                        surfaceView,
                        bitmap,
                        { resultCode ->
                            if (cont.isActive) {
                                cont.resume(resultCode)
                            }
                        },
                        handler,
                    )
                } catch (e: Throwable) {
                    if (cont.isActive) {
                        cont.resume(PixelCopy.ERROR_UNKNOWN)
                    }
                }
            }
        } finally {
            copyThread.quitSafely()
        }

        return try {
            if (copyResult != PixelCopy.SUCCESS) {
                Result.failure(IllegalStateException("硬件画面截图失败（错误码 $copyResult）。"))
            } else {
                withContext(Dispatchers.IO) {
                    outputFile.parentFile?.mkdirs()
                    FileOutputStream(outputFile).use { fos ->
                        val ok = bitmap.compress(Bitmap.CompressFormat.PNG, 100, fos)
                        fos.flush()
                        if (!ok || outputFile.length() <= 0L) {
                            throw IllegalStateException("PNG 编码失败。")
                        }
                    }
                    Result.success(outputFile)
                }
            }
        } catch (e: Throwable) {
            deleteTempCaptureQuietly(outputFile.absolutePath)
            Result.failure(e)
        } finally {
            bitmap.recycle()
        }
    }

    fun formatByteSize(bytes: Long): String {
        val safe = bytes.coerceAtLeast(0L)
        return when {
            safe >= 1024L * 1024L * 1024L -> String.format(Locale.US, "%.2f GB", safe / (1024.0 * 1024.0 * 1024.0))
            safe >= 1024L * 1024L -> String.format(Locale.US, "%.1f MB", safe / (1024.0 * 1024.0))
            safe >= 1024L -> String.format(Locale.US, "%.0f KB", safe / 1024.0)
            else -> "$safe B"
        }
    }

    fun formatDurationClock(durationMs: Long): String {
        val totalSeconds = (durationMs / 1000L).coerceAtLeast(0L)
        val hours = totalSeconds / 3600L
        val minutes = (totalSeconds % 3600L) / 60L
        val seconds = totalSeconds % 60L
        return if (hours > 0L) {
            String.format(Locale.US, "%d:%02d:%02d", hours, minutes, seconds)
        } else {
            String.format(Locale.US, "%02d:%02d", minutes, seconds)
        }
    }

    private fun exportFileToMediaStore(
        context: Context,
        tempFile: File,
        displayName: String,
        mimeType: String,
        collection: android.net.Uri,
        relativePath: String,
        displayRelativePath: String,
        deleteTempOnFinish: Boolean,
    ): MediaExportResult {
        try {
            if (!tempFile.exists() || !tempFile.isFile || tempFile.length() <= 0L) {
                return MediaExportResult(
                    ok = false,
                    displayName = displayName,
                    relativePath = displayRelativePath,
                    error = "导出源文件不存在或为空。",
                )
            }

            val sizeBytes = tempFile.length()
            val resolver = context.applicationContext.contentResolver
            val values = ContentValues().apply {
                put(MediaStore.MediaColumns.DISPLAY_NAME, displayName)
                put(MediaStore.MediaColumns.MIME_TYPE, mimeType)
                put(MediaStore.MediaColumns.RELATIVE_PATH, relativePath)
                put(MediaStore.MediaColumns.IS_PENDING, 1)
            }

            val insertedUri = resolver.insert(collection, values)
                ?: return MediaExportResult(
                    ok = false,
                    displayName = displayName,
                    relativePath = displayRelativePath,
                    error = "无法在系统相册中创建媒体记录。",
                )

            try {
                resolver.openOutputStream(insertedUri)?.use { out ->
                    FileInputStream(tempFile).use { input ->
                        val buffer = ByteArray(64 * 1024)
                        while (true) {
                            val read = input.read(buffer)
                            if (read <= 0) break
                            out.write(buffer, 0, read)
                        }
                        out.flush()
                    }
                } ?: throw IllegalStateException("无法打开系统相册写入流。")

                val commitValues = ContentValues().apply {
                    put(MediaStore.MediaColumns.IS_PENDING, 0)
                }
                resolver.update(insertedUri, commitValues, null, null)

                return MediaExportResult(
                    ok = true,
                    displayName = displayName,
                    relativePath = displayRelativePath,
                    sizeBytes = sizeBytes,
                    contentUri = insertedUri.toString(),
                )
            } catch (e: Throwable) {
                try {
                    resolver.delete(insertedUri, null, null)
                } catch (_: Throwable) {
                }
                return MediaExportResult(
                    ok = false,
                    displayName = displayName,
                    relativePath = displayRelativePath,
                    error = "保存到相册失败：${e.message ?: "写入异常"}",
                )
            }
        } finally {
            if (deleteTempOnFinish) {
                deleteTempCaptureQuietly(tempFile.absolutePath)
            }
        }
    }

    private fun ensureExtension(name: String, ext: String): String {
        val trimmed = name.trim().ifBlank { "RemoteDesk_${System.currentTimeMillis()}" }
        return if (trimmed.endsWith(".$ext", ignoreCase = true)) trimmed else "$trimmed.$ext"
    }
}

package com.remotedesk.android.ui.qr

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.ImageFormat
import android.graphics.SurfaceTexture
import android.hardware.camera2.CameraCaptureSession
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraDevice
import android.hardware.camera2.CameraManager
import android.hardware.camera2.CaptureRequest
import android.media.Image
import android.media.ImageReader
import android.net.Uri
import android.os.Handler
import android.os.HandlerThread
import android.util.Size
import android.view.Surface
import android.view.TextureView
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.CameraAlt
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.ContentCopy
import androidx.compose.material.icons.rounded.ContentPaste
import androidx.compose.material.icons.rounded.PhotoLibrary
import androidx.compose.material.icons.rounded.QrCode2
import androidx.compose.material.icons.rounded.Warning
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size as ComposeSize
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.core.content.ContextCompat
import com.google.zxing.BarcodeFormat
import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.EncodeHintType
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.RGBLuminanceSource
import com.google.zxing.common.BitMatrix
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.qrcode.QRCodeReader
import com.google.zxing.qrcode.QRCodeWriter
import com.google.zxing.qrcode.decoder.ErrorCorrectionLevel
import com.remotedesk.android.models.DirectP2PInviteUri
import com.remotedesk.android.ui.theme.LocalMobilePalette
import com.remotedesk.android.ui.theme.RDPrimaryButton
import com.remotedesk.android.ui.theme.RDQuietButton
import com.remotedesk.android.ui.theme.RDSubtleCard
import java.util.EnumMap
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong

/**
 * Pure-ZXing QR code encoder & decoder helpers (unit-testable on JVM without Android framework).
 */
object DirectP2PQrCodec {
    private val decodeHints: Map<DecodeHintType, Any> = EnumMap<DecodeHintType, Any>(DecodeHintType::class.java).apply {
        put(DecodeHintType.TRY_HARDER, true)
        put(DecodeHintType.CHARACTER_SET, "UTF-8")
    }

    fun encodeMatrix(content: String, quietZoneModules: Int = 2): BitMatrix? {
        if (content.isBlank()) return null
        return try {
            val hints = EnumMap<EncodeHintType, Any>(EncodeHintType::class.java).apply {
                put(EncodeHintType.CHARACTER_SET, "UTF-8")
                put(EncodeHintType.ERROR_CORRECTION, ErrorCorrectionLevel.M)
                put(EncodeHintType.MARGIN, quietZoneModules.coerceAtLeast(1))
            }
            QRCodeWriter().encode(content, BarcodeFormat.QR_CODE, 0, 0, hints)
        } catch (_: Exception) {
            null
        }
    }

    fun decodeFromRgbPixels(pixels: IntArray, width: Int, height: Int): String? {
        if (width <= 0 || height <= 0 || pixels.size < width * height) return null
        val reader = QRCodeReader()
        return try {
            val source = RGBLuminanceSource(width, height, pixels)
            reader.decode(BinaryBitmap(HybridBinarizer(source)), decodeHints).text?.trim()
        } catch (_: Exception) {
            null
        } finally {
            reader.reset()
        }
    }

    fun decodeFromYuvPlane(yPlane: ByteArray, width: Int, height: Int): String? {
        if (width <= 0 || height <= 0 || yPlane.size < width * height) return null
        val reader = QRCodeReader()
        return try {
            val source = PlanarYUVLuminanceSource(
                yPlane,
                width,
                height,
                0,
                0,
                width,
                height,
                false,
            )
            reader.decode(BinaryBitmap(HybridBinarizer(source)), decodeHints).text?.trim()
        } catch (_: Exception) {
            null
        } finally {
            reader.reset()
        }
    }

    fun decodeFromBitmap(bitmap: Bitmap): String? {
        val maxDim = 1024
        val scaled = if (bitmap.width > maxDim || bitmap.height > maxDim) {
            val ratio = minOf(maxDim.toFloat() / bitmap.width, maxDim.toFloat() / bitmap.height)
            Bitmap.createScaledBitmap(
                bitmap,
                (bitmap.width * ratio).toInt().coerceAtLeast(1),
                (bitmap.height * ratio).toInt().coerceAtLeast(1),
                true,
            )
        } else {
            bitmap
        }
        val pixels = IntArray(scaled.width * scaled.height)
        scaled.getPixels(pixels, 0, scaled.width, 0, 0, scaled.width, scaled.height)
        val result = decodeFromRgbPixels(pixels, scaled.width, scaled.height)
        if (scaled !== bitmap) {
            scaled.recycle()
        }
        return result
    }

    fun decodeFromImageUri(context: Context, uri: Uri): String? {
        return try {
            context.contentResolver.openInputStream(uri)?.use { stream ->
                val bmp = BitmapFactory.decodeStream(stream) ?: return null
                try {
                    decodeFromBitmap(bmp)
                } finally {
                    bmp.recycle()
                }
            }
        } catch (_: Exception) {
            null
        }
    }
}

@Composable
fun QrCodeCanvas(
    content: String,
    modifier: Modifier = Modifier,
) {
    val matrix = remember(content) { DirectP2PQrCodec.encodeMatrix(content, quietZoneModules = 2) }
    Box(
        modifier = modifier
            .clip(RoundedCornerShape(14.dp))
            .background(Color.White)
            .border(1.dp, Color.Black.copy(alpha = 0.08f), RoundedCornerShape(14.dp))
            .padding(10.dp),
        contentAlignment = Alignment.Center,
    ) {
        if (matrix != null) {
            Canvas(modifier = Modifier.fillMaxSize()) {
                val cols = matrix.width
                val rows = matrix.height
                if (cols <= 0 || rows <= 0) return@Canvas
                val cellW = size.width / cols
                val cellH = size.height / rows
                for (y in 0 until rows) {
                    for (x in 0 until cols) {
                        if (matrix.get(x, y)) {
                            drawRect(
                                color = Color(0xFF111111),
                                topLeft = Offset(x * cellW, y * cellH),
                                size = ComposeSize(cellW + 0.5f, cellH + 0.5f),
                            )
                        }
                    }
                }
            }
        } else {
            Text(
                text = "二维码生成失败",
                fontSize = 12.sp,
                color = Color(0xFF6E6E73),
            )
        }
    }
}

@Composable
fun DirectP2PQrDisplayDialog(
    inviteUri: String,
    label: String?,
    onCopyUri: () -> Unit,
    onDismiss: () -> Unit,
) {
    val palette = LocalMobilePalette.current
    val masked = remember(inviteUri) { DirectP2PInviteUri.maskForDisplay(inviteUri) }

    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false),
    ) {
        Surface(
            modifier = Modifier
                .fillMaxWidth(0.90f)
                .widthIn(max = 400.dp),
            shape = RoundedCornerShape(20.dp),
            color = palette.card,
            border = BorderStroke(1.dp, palette.cardBorder),
            shadowElevation = 12.dp,
        ) {
            Column(
                modifier = Modifier.padding(18.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween,
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        Icon(
                            imageVector = Icons.Rounded.QrCode2,
                            contentDescription = null,
                            tint = palette.accent,
                            modifier = Modifier.size(22.dp),
                        )
                        Text(
                            text = "P2P 组网二维码",
                            fontSize = 17.sp,
                            fontWeight = FontWeight.Bold,
                            color = palette.ink,
                        )
                    }
                    IconButton(onClick = onDismiss) {
                        Icon(Icons.Rounded.Close, contentDescription = "关闭", tint = palette.muted)
                    }
                }

                if (!label.isNullOrBlank()) {
                    Text(
                        text = label,
                        fontSize = 13.5.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = palette.ink,
                    )
                }

                QrCodeCanvas(
                    content = inviteUri,
                    modifier = Modifier
                        .size(230.dp),
                )

                Text(
                    text = masked,
                    fontSize = 11.5.sp,
                    fontFamily = FontFamily.Monospace,
                    color = palette.muted,
                    textAlign = TextAlign.Center,
                )

                RDSubtleCard(padding = 10.dp, modifier = Modifier.fillMaxWidth()) {
                    Row(
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                        verticalAlignment = Alignment.Top,
                    ) {
                        Icon(
                            imageVector = Icons.Rounded.Warning,
                            contentDescription = null,
                            tint = palette.warning,
                            modifier = Modifier.size(16.dp).padding(top = 1.dp),
                        )
                        Text(
                            text = "此二维码包含私密组网密钥与设备控制鉴权凭证，请仅使用本人设备扫码导入。",
                            fontSize = 11.5.sp,
                            lineHeight = 16.sp,
                            color = palette.muted,
                        )
                    }
                }

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    RDPrimaryButton(
                        onClick = onCopyUri,
                        modifier = Modifier.weight(1f),
                        contentPadding = PaddingValues(vertical = 10.dp),
                    ) {
                        Icon(Icons.Rounded.ContentCopy, contentDescription = null, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(5.dp))
                        Text("复制口令", fontSize = 13.5.sp, fontWeight = FontWeight.SemiBold)
                    }
                    RDQuietButton(
                        onClick = onDismiss,
                        contentPadding = PaddingValues(horizontal = 16.dp, vertical = 10.dp),
                    ) {
                        Text("关闭", fontSize = 13.5.sp)
                    }
                }
            }
        }
    }
}

@Composable
fun DirectP2PQrScannerDialog(
    onScannedUri: (String) -> Unit,
    onFallbackPaste: () -> Unit,
    onDismiss: () -> Unit,
) {
    val context = LocalContext.current
    val palette = LocalMobilePalette.current

    var hasCameraPermission by remember {
        mutableStateOf(
            ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) ==
                PackageManager.PERMISSION_GRANTED,
        )
    }
    val hasCameraHardware = remember {
        context.packageManager.hasSystemFeature(PackageManager.FEATURE_CAMERA_ANY)
    }
    var permissionDenied by remember { mutableStateOf(false) }
    var scannerError by remember { mutableStateOf<String?>(null) }

    val permissionLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.RequestPermission(),
    ) { granted ->
        hasCameraPermission = granted
        if (!granted) {
            permissionDenied = true
        }
    }

    val galleryLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.GetContent(),
    ) { uri ->
        if (uri != null) {
            val decoded = DirectP2PQrCodec.decodeFromImageUri(context, uri)
            if (decoded != null) {
                val parsed = DirectP2PInviteUri.tryParse(decoded)
                if (parsed.ok) {
                    onScannedUri(decoded)
                } else {
                    scannerError = parsed.error ?: "图片中的二维码不是有效的 RemoteDesk P2P 口令。"
                }
            } else {
                scannerError = "未能从所选图片中识别出二维码，请尝试更清晰的截图或手动粘贴口令。"
            }
        }
    }

    LaunchedEffect(Unit) {
        if (hasCameraHardware && !hasCameraPermission) {
            permissionLauncher.launch(Manifest.permission.CAMERA)
        }
    }

    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false),
    ) {
        Surface(
            modifier = Modifier
                .fillMaxWidth(0.92f)
                .widthIn(max = 440.dp),
            shape = RoundedCornerShape(20.dp),
            color = palette.card,
            border = BorderStroke(1.dp, palette.cardBorder),
            shadowElevation = 12.dp,
        ) {
            Column(
                modifier = Modifier.padding(18.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween,
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        Icon(
                            imageVector = Icons.Rounded.CameraAlt,
                            contentDescription = null,
                            tint = palette.accent,
                            modifier = Modifier.size(21.dp),
                        )
                        Text(
                            text = "扫码导入 P2P 组网",
                            fontSize = 17.sp,
                            fontWeight = FontWeight.Bold,
                            color = palette.ink,
                        )
                    }
                    IconButton(onClick = onDismiss) {
                        Icon(Icons.Rounded.Close, contentDescription = "关闭", tint = palette.muted)
                    }
                }

                if (hasCameraHardware && hasCameraPermission) {
                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .aspectRatio(1f)
                            .clip(RoundedCornerShape(14.dp))
                            .background(Color.Black),
                        contentAlignment = Alignment.Center,
                    ) {
                        Camera2QrPreview(
                            onCodeDetected = { raw ->
                                val parsed = DirectP2PInviteUri.tryParse(raw)
                                if (parsed.ok) {
                                    onScannedUri(raw)
                                } else {
                                    scannerError = parsed.error ?: "扫描到的二维码不是有效的 P2P 组网口令。"
                                }
                            },
                            onCameraError = { err ->
                                scannerError = err
                            },
                        )

                        // Scanning reticle overlay
                        Box(
                            modifier = Modifier
                                .size(200.dp)
                                .border(2.dp, palette.accent, RoundedCornerShape(16.dp)),
                        )
                    }

                    Text(
                        text = "请将电脑端或其他设备展示的 P2P 组网二维码对准取景框",
                        fontSize = 12.sp,
                        color = palette.muted,
                        textAlign = TextAlign.Center,
                        modifier = Modifier.fillMaxWidth(),
                    )
                } else {
                    RDSubtleCard(padding = 16.dp, modifier = Modifier.fillMaxWidth()) {
                        Column(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalAlignment = Alignment.CenterHorizontally,
                            verticalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.CameraAlt,
                                contentDescription = null,
                                tint = palette.muted,
                                modifier = Modifier.size(34.dp),
                            )
                            Text(
                                text = when {
                                    !hasCameraHardware -> "当前设备未检测到可用摄像头"
                                    permissionDenied -> "未授予相机权限，无法打开摄像头扫码"
                                    else -> "正在请求相机权限以扫描二维码…"
                                },
                                fontSize = 13.5.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = palette.ink,
                                textAlign = TextAlign.Center,
                            )
                            Text(
                                text = "您可以选择从相册导入二维码截图，或直接粘贴 remotedesk://p2p/v1/... 组网口令。",
                                fontSize = 12.sp,
                                color = palette.muted,
                                textAlign = TextAlign.Center,
                            )
                            if (hasCameraHardware && permissionDenied) {
                                RDQuietButton(onClick = { permissionLauncher.launch(Manifest.permission.CAMERA) }) {
                                    Text("重新请求相机权限", fontSize = 12.5.sp)
                                }
                            }
                        }
                    }
                }

                val err = scannerError
                if (!err.isNullOrEmpty()) {
                    Text(
                        text = err,
                        fontSize = 12.sp,
                        color = palette.danger,
                    )
                }

                HorizontalDivider(color = palette.line)

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    RDQuietButton(
                        onClick = { galleryLauncher.launch("image/*") },
                        modifier = Modifier.weight(1f),
                        contentPadding = PaddingValues(vertical = 10.dp),
                    ) {
                        Icon(Icons.Rounded.PhotoLibrary, contentDescription = null, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(5.dp))
                        Text("相册识别", fontSize = 13.sp)
                    }
                    RDPrimaryButton(
                        onClick = onFallbackPaste,
                        modifier = Modifier.weight(1f),
                        contentPadding = PaddingValues(vertical = 10.dp),
                    ) {
                        Icon(Icons.Rounded.ContentPaste, contentDescription = null, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(5.dp))
                        Text("手动粘贴口令", fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
                    }
                }
            }
        }
    }
}

@Composable
private fun Camera2QrPreview(
    onCodeDetected: (String) -> Unit,
    onCameraError: (String) -> Unit,
) {
    val context = LocalContext.current
    val controller = remember { Camera2QrController(context, onCodeDetected, onCameraError) }

    DisposableEffect(controller) {
        onDispose {
            controller.stop()
        }
    }

    AndroidView(
        factory = { ctx ->
            TextureView(ctx).apply {
                surfaceTextureListener = object : TextureView.SurfaceTextureListener {
                    override fun onSurfaceTextureAvailable(surface: SurfaceTexture, width: Int, height: Int) {
                        controller.start(surface, width, height)
                    }

                    override fun onSurfaceTextureSizeChanged(surface: SurfaceTexture, width: Int, height: Int) = Unit

                    override fun onSurfaceTextureDestroyed(surface: SurfaceTexture): Boolean {
                        controller.stop()
                        return true
                    }

                    override fun onSurfaceTextureUpdated(surface: SurfaceTexture) = Unit
                }
            }
        },
        modifier = Modifier.fillMaxSize(),
    )
}

private class Camera2QrController(
    private val context: Context,
    private val onCodeDetected: (String) -> Unit,
    private val onCameraError: (String) -> Unit,
) {
    private var bgThread: HandlerThread? = null
    private var bgHandler: Handler? = null
    private var cameraDevice: CameraDevice? = null
    private var captureSession: CameraCaptureSession? = null
    private var imageReader: ImageReader? = null
    private val detected = AtomicBoolean(false)
    private val lastDecodeAtMs = AtomicLong(0L)
    private val mainHandler = Handler(context.mainLooper)

    @SuppressLint("MissingPermission")
    fun start(surfaceTexture: SurfaceTexture, viewWidth: Int, viewHeight: Int) {
        stop()
        detected.set(false)

        val thread = HandlerThread("rd-qr-camera").apply { start() }
        val handler = Handler(thread.looper)
        bgThread = thread
        bgHandler = handler

        try {
            val manager = context.getSystemService(Context.CAMERA_SERVICE) as? CameraManager
            if (manager == null) {
                postError("无法访问系统相机服务，请改用相册识别或手动粘贴口令。")
                return
            }

            val cameraId = selectBackCameraId(manager)
            if (cameraId == null) {
                postError("未找到可用的后置摄像头，请改用相册识别或手动粘贴口令。")
                return
            }

            val characteristics = manager.getCameraCharacteristics(cameraId)
            val map = characteristics.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)
            val analysisSize = chooseAnalysisSize(map?.getOutputSizes(ImageFormat.YUV_420_888))
            val previewSize = choosePreviewSize(map?.getOutputSizes(SurfaceTexture::class.java), viewWidth, viewHeight)
            surfaceTexture.setDefaultBufferSize(previewSize.width, previewSize.height)

            val reader = ImageReader.newInstance(
                analysisSize.width,
                analysisSize.height,
                ImageFormat.YUV_420_888,
                2,
            )
            reader.setOnImageAvailableListener({ r ->
                val image = try {
                    r.acquireLatestImage()
                } catch (_: Exception) {
                    null
                } ?: return@setOnImageAvailableListener
                try {
                    processImage(image)
                } finally {
                    image.close()
                }
            }, handler)
            imageReader = reader

            manager.openCamera(
                cameraId,
                object : CameraDevice.StateCallback() {
                    override fun onOpened(camera: CameraDevice) {
                        cameraDevice = camera
                        createCaptureSession(camera, surfaceTexture, reader, handler)
                    }

                    override fun onDisconnected(camera: CameraDevice) {
                        camera.close()
                        cameraDevice = null
                    }

                    override fun onError(camera: CameraDevice, error: Int) {
                        camera.close()
                        cameraDevice = null
                        postError("摄像头打开失败（错误码 $error），请改用相册识别或手动粘贴口令。")
                    }
                },
                handler,
            )
        } catch (e: Exception) {
            postError("摄像头启动失败：${e.message ?: "请检查权限"}，可改用相册识别或粘贴口令。")
        }
    }

    @Suppress("DEPRECATION")
    private fun createCaptureSession(
        camera: CameraDevice,
        surfaceTexture: SurfaceTexture,
        reader: ImageReader,
        handler: Handler,
    ) {
        try {
            val previewSurface = Surface(surfaceTexture)
            val targets = listOf(previewSurface, reader.surface)
            camera.createCaptureSession(
                targets,
                object : CameraCaptureSession.StateCallback() {
                    override fun onConfigured(session: CameraCaptureSession) {
                        captureSession = session
                        try {
                            val req = camera.createCaptureRequest(CameraDevice.TEMPLATE_PREVIEW).apply {
                                addTarget(previewSurface)
                                addTarget(reader.surface)
                                set(
                                    CaptureRequest.CONTROL_AF_MODE,
                                    CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_PICTURE,
                                )
                            }
                            session.setRepeatingRequest(req.build(), null, handler)
                        } catch (e: Exception) {
                            postError("相机预览启动失败：${e.message ?: "未知错误"}")
                        }
                    }

                    override fun onConfigureFailed(session: CameraCaptureSession) {
                        postError("相机预览会话配置失败，请改用相册识别或手动粘贴口令。")
                    }
                },
                handler,
            )
        } catch (e: Exception) {
            postError("无法配置相机取景：${e.message ?: "未知错误"}")
        }
    }

    private fun processImage(image: Image) {
        if (detected.get()) return
        val now = System.currentTimeMillis()
        if (now - lastDecodeAtMs.get() < 220L) return
        lastDecodeAtMs.set(now)

        val plane = image.planes.firstOrNull() ?: return
        val width = image.width
        val height = image.height
        val rowStride = plane.rowStride
        val pixelStride = plane.pixelStride
        val buffer = plane.buffer
        val yData = ByteArray(width * height)

        if (pixelStride == 1 && rowStride == width) {
            buffer.get(yData)
        } else {
            val rowBuf = ByteArray(rowStride)
            for (row in 0 until height) {
                val remaining = buffer.remaining()
                if (remaining <= 0) break
                val toRead = minOf(rowStride, remaining)
                buffer.get(rowBuf, 0, toRead)
                if (pixelStride == 1) {
                    System.arraycopy(rowBuf, 0, yData, row * width, minOf(width, toRead))
                } else {
                    for (col in 0 until width) {
                        val srcIdx = col * pixelStride
                        if (srcIdx < toRead) {
                            yData[row * width + col] = rowBuf[srcIdx]
                        }
                    }
                }
            }
        }

        val text = DirectP2PQrCodec.decodeFromYuvPlane(yData, width, height)
        if (!text.isNullOrBlank()) {
            val parsed = DirectP2PInviteUri.tryParse(text)
            if (parsed.ok) {
                if (detected.compareAndSet(false, true)) {
                    mainHandler.post { onCodeDetected(text) }
                }
            } else {
                mainHandler.post {
                    onCameraError(parsed.error ?: "扫描到的二维码不是有效的 RemoteDesk P2P 口令。")
                }
            }
        }
    }

    fun stop() {
        try {
            captureSession?.close()
        } catch (_: Exception) {
        }
        captureSession = null
        try {
            cameraDevice?.close()
        } catch (_: Exception) {
        }
        cameraDevice = null
        try {
            imageReader?.close()
        } catch (_: Exception) {
        }
        imageReader = null
        bgThread?.quitSafely()
        bgThread = null
        bgHandler = null
    }

    private fun postError(msg: String) {
        mainHandler.post { onCameraError(msg) }
    }

    private fun selectBackCameraId(manager: CameraManager): String? {
        var fallback: String? = null
        for (id in manager.cameraIdList) {
            val facing = manager.getCameraCharacteristics(id).get(CameraCharacteristics.LENS_FACING)
            if (facing == CameraCharacteristics.LENS_FACING_BACK) return id
            if (fallback == null) fallback = id
        }
        return fallback
    }

    private fun chooseAnalysisSize(sizes: Array<Size>?): Size {
        if (sizes.isNullOrEmpty()) return Size(640, 480)
        return sizes
            .filter { it.width in 480..1280 && it.height in 360..960 }
            .minByOrNull { kotlin.math.abs(it.width * it.height - 640 * 480) }
            ?: sizes.minByOrNull { it.width * it.height }
            ?: Size(640, 480)
    }

    private fun choosePreviewSize(sizes: Array<Size>?, viewWidth: Int, viewHeight: Int): Size {
        if (sizes.isNullOrEmpty()) return Size(1280, 720)
        val target = (viewWidth.coerceAtLeast(640)) * (viewHeight.coerceAtLeast(480))
        return sizes
            .filter { it.width <= 1920 && it.height <= 1080 }
            .minByOrNull { kotlin.math.abs(it.width * it.height - target) }
            ?: sizes.first()
    }
}

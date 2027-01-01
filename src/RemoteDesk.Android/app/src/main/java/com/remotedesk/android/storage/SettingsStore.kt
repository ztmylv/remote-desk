package com.remotedesk.android.storage

import android.content.Context
import com.remotedesk.android.models.AccountSettings
import com.remotedesk.android.models.DeviceProfile
import com.remotedesk.android.models.DirectP2PCachedDevice
import com.remotedesk.android.models.DirectP2PConfig
import com.remotedesk.android.models.EasyTierConfig
import com.remotedesk.android.models.NetworkMode
import com.remotedesk.android.models.RemoteDeskException
import com.remotedesk.android.models.ReplaySettingsPolicy
import com.remotedesk.android.models.StreamOptions
import com.remotedesk.android.network.PublicRelayCache
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.decodeFromString
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import java.io.File
import java.util.UUID

@Serializable
data class AppSettings(
    val devices: List<DeviceProfile> = emptyList(),
    val sunshinePath: String? = null,
    val easyTierPath: String? = null,
    val easyTier: EasyTierConfig? = null,
    val downloadMirrorPrefix: String? = null,
    val updateRepository: String? = null,
    val useDarkTheme: Boolean = false,
    val hostModeEnabled: Boolean = false,
    val defaultStream: StreamOptions? = null,
    val account: AccountSettings? = null,
    val networkMode: NetworkMode? = null,
    val directP2P: DirectP2PConfig? = null,
    val directP2PCachedDevices: List<DirectP2PCachedDevice>? = null,
    val publicRelayCache: PublicRelayCache? = null,
    val localDeviceKey: String? = null,
    val localDeviceName: String? = null,
    val deviceAliases: Map<String, String>? = null,
    val pairedDeviceIds: List<String>? = null,
    val securityPinRequired: Boolean = false,
    val securityPinSalt: String? = null,
    val securityPinHash: String? = null,
    @SerialName("autoMatchResolutionOptIn") val autoMatchResolution: Boolean = false,
    val autoSyncClipboard: Boolean = true,
    val replayBufferEnabled: Boolean = ReplaySettingsPolicy.DEFAULT_ENABLED,
    val replayDurationSeconds: Int = ReplaySettingsPolicy.DEFAULT_DURATION_SECONDS,
    val replayMaxMemoryMb: Int = ReplaySettingsPolicy.DEFAULT_MAX_MEMORY_MB,
) {
    fun getEffectiveNetworkMode(): NetworkMode = NetworkMode.resolveEffective(this)
}

class SettingsStore(
    val settingsFile: File,
    private val keyDirectoryOverride: File? = null,
) {
    constructor(context: Context) : this(getDefaultSettingsFile(context), null)

    private val json = Json {
        ignoreUnknownKeys = true
        encodeDefaults = true
        prettyPrint = true
    }

    @Serializable
    private data class StoredDeviceEntry(
        val name: String? = null,
        val hostAddress: String? = null,
        val stream: StreamOptions? = null,
        val streamAppName: String? = null,
    )

    @Serializable
    private data class StoredSettingsDocument(
        val devices: List<StoredDeviceEntry?>? = null,
        val sunshinePath: String? = null,
        val easyTierPath: String? = null,
        val easyTier: EasyTierConfig? = null,
        val downloadMirrorPrefix: String? = null,
        val updateRepository: String? = null,
        val useDarkTheme: Boolean? = null,
        val hostModeEnabled: Boolean? = null,
        val defaultStream: StreamOptions? = null,
        val account: AccountSettings? = null,
        val networkMode: NetworkMode? = null,
        val directP2P: DirectP2PConfig? = null,
        val directP2PCachedDevices: List<DirectP2PCachedDevice>? = null,
        val publicRelayCache: PublicRelayCache? = null,
        val localDeviceKey: String? = null,
        val localDeviceName: String? = null,
        val deviceAliases: Map<String, String>? = null,
        val pairedDeviceIds: List<String>? = null,
        val securityPinRequired: Boolean? = null,
        val securityPinSalt: String? = null,
        val securityPinHash: String? = null,
        val autoMatchResolutionOptIn: Boolean? = null,
        val autoSyncClipboard: Boolean? = null,
        val replayBufferEnabled: Boolean? = null,
        val replayDurationSeconds: Int? = null,
        val replayMaxMemoryMb: Int? = null,
        val device: StoredDeviceEntry? = null,
    )

    fun load(): AppSettings {
        if (!settingsFile.exists()) {
            return AppSettings()
        }

        val rawText = settingsFile.readText(Charsets.UTF_8)
        val stored = json.decodeFromString<StoredSettingsDocument>(rawText)

        val migratedDevices = mutableListOf<DeviceProfile>()
        val rawDevices = stored.devices
        if (rawDevices != null) {
            for (entry in rawDevices) {
                if (entry == null) {
                    throw RemoteDeskException.InvalidData("设备列表包含空记录。")
                }
                val name = entry.name?.trim().orEmpty()
                val host = entry.hostAddress?.trim().orEmpty()
                if (name.isEmpty() || host.isEmpty()) continue
                migratedDevices.add(
                    DeviceProfile.create(
                        name = name,
                        hostAddress = host,
                        stream = entry.stream,
                        streamAppName = entry.streamAppName,
                    ),
                )
            }
        }

        val legacy = stored.device
        if (migratedDevices.isEmpty() && legacy != null) {
            val name = legacy.name?.trim().orEmpty()
            val host = legacy.hostAddress?.trim().orEmpty()
            if (name.isNotEmpty() && host.isNotEmpty()) {
                migratedDevices.add(
                    DeviceProfile.create(
                        name = name,
                        hostAddress = host,
                        stream = legacy.stream,
                        streamAppName = legacy.streamAppName,
                    ),
                )
            }
        }

        val validatedDefaultStream = stored.defaultStream?.validate()
        val validatedEasyTier = if (stored.easyTier?.enabled == true) {
            EasyTierConfig.validate(stored.easyTier)
        } else {
            stored.easyTier
        }

        val normalizedLocalName = stored.localDeviceName?.trim()?.takeIf { it.isNotEmpty() }

        val normalizedAliases: Map<String, String>? = stored.deviceAliases?.let { raw ->
            val dict = LinkedHashMap<String, String>()
            for ((k, v) in raw) {
                val kt = k.trim()
                val vt = v.trim()
                if (kt.isNotEmpty() && vt.isNotEmpty()) {
                    dict[kt] = vt
                }
            }
            dict.takeIf { it.isNotEmpty() }
        }

        val normalizedCachedDevices = normalizeCachedDevices(stored.directP2PCachedDevices)

        return AppSettings(
            devices = migratedDevices,
            sunshinePath = stored.sunshinePath,
            easyTierPath = stored.easyTierPath,
            easyTier = validatedEasyTier,
            downloadMirrorPrefix = stored.downloadMirrorPrefix,
            updateRepository = stored.updateRepository,
            useDarkTheme = stored.useDarkTheme ?: false,
            hostModeEnabled = stored.hostModeEnabled ?: false,
            defaultStream = validatedDefaultStream,
            account = stored.account,
            networkMode = stored.networkMode,
            directP2P = stored.directP2P,
            directP2PCachedDevices = normalizedCachedDevices,
            publicRelayCache = stored.publicRelayCache,
            localDeviceKey = stored.localDeviceKey,
            localDeviceName = normalizedLocalName,
            deviceAliases = normalizedAliases,
            pairedDeviceIds = stored.pairedDeviceIds,
            securityPinRequired = stored.securityPinRequired ?: false,
            securityPinSalt = stored.securityPinSalt,
            securityPinHash = stored.securityPinHash,
            autoMatchResolution = stored.autoMatchResolutionOptIn ?: false,
            autoSyncClipboard = stored.autoSyncClipboard ?: true,
            replayBufferEnabled = stored.replayBufferEnabled ?: ReplaySettingsPolicy.DEFAULT_ENABLED,
            replayDurationSeconds = ReplaySettingsPolicy.normalizeDurationSeconds(stored.replayDurationSeconds),
            replayMaxMemoryMb = ReplaySettingsPolicy.normalizeMaxMemoryMb(stored.replayMaxMemoryMb),
        )
    }

    fun save(settings: AppSettings) {
        settings.defaultStream?.validate()
        if (settings.easyTier?.enabled == true) {
            EasyTierConfig.validate(settings.easyTier)
        }

        val protectedDirectP2P = settings.directP2P?.ensureSecretProtected(keyDirectoryOverride = keyDirectoryOverride)
        val normalizedCachedDevices = normalizeCachedDevices(settings.directP2PCachedDevices)

        val normalized = settings.copy(
            directP2P = protectedDirectP2P,
            directP2PCachedDevices = normalizedCachedDevices,
            replayDurationSeconds = ReplaySettingsPolicy.normalizeDurationSeconds(settings.replayDurationSeconds),
            replayMaxMemoryMb = ReplaySettingsPolicy.normalizeMaxMemoryMb(settings.replayMaxMemoryMb),
        )

        val dir = settingsFile.parentFile
        dir?.mkdirs()

        val encoded = json.encodeToString(normalized)
        val tempFile = File(dir, ".${settingsFile.name}.${UUID.randomUUID()}.tmp")
        try {
            tempFile.writeText(encoded, Charsets.UTF_8)
            if (settingsFile.exists()) {
                if (!tempFile.renameTo(settingsFile)) {
                    settingsFile.writeText(encoded, Charsets.UTF_8)
                    tempFile.delete()
                }
            } else {
                if (!tempFile.renameTo(settingsFile)) {
                    settingsFile.writeText(encoded, Charsets.UTF_8)
                    tempFile.delete()
                }
            }
        } finally {
            if (tempFile.exists()) {
                tempFile.delete()
            }
        }
    }

    private fun normalizeCachedDevices(
        devices: List<DirectP2PCachedDevice>?,
    ): List<DirectP2PCachedDevice>? {
        if (devices.isNullOrEmpty()) return null
        val byKey = LinkedHashMap<String, DirectP2PCachedDevice>()
        for (item in devices) {
            val key = item.deviceKey.trim()
            if (key.isEmpty()) continue
            val existing = byKey[key.lowercase()]
            if (existing == null || item.lastSeenUtc >= existing.lastSeenUtc) {
                byKey[key.lowercase()] = item.copy(deviceKey = key)
            }
        }
        return byKey.values
            .sortedWith(
                compareByDescending<DirectP2PCachedDevice> { it.lastSeenUtc }
                    .thenBy(String.CASE_INSENSITIVE_ORDER) { it.deviceKey },
            )
            .takeIf { it.isNotEmpty() }
    }

    companion object {
        fun getDefaultSettingsFile(context: Context): File =
            File(context.applicationContext.filesDir, "settings.json")
    }
}

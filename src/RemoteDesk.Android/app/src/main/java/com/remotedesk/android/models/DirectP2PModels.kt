package com.remotedesk.android.models

import com.remotedesk.android.network.PublicRelayCatalog
import com.remotedesk.android.security.CryptoHexHelpers
import com.remotedesk.android.security.SecretProtector
import com.remotedesk.android.storage.AppSettings
import kotlinx.serialization.ExperimentalSerializationApi
import kotlinx.serialization.KSerializer
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.descriptors.PrimitiveKind
import kotlinx.serialization.descriptors.PrimitiveSerialDescriptor
import kotlinx.serialization.descriptors.SerialDescriptor
import kotlinx.serialization.encodeToString
import kotlinx.serialization.encoding.Decoder
import kotlinx.serialization.encoding.Encoder
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonDecoder
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.intOrNull
import java.io.File
import java.security.SecureRandom
import java.util.Base64
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

@Serializable(with = NetworkModeSerializer::class)
enum class NetworkMode(
    val jsonValue: String,
    val displayLabel: String,
) {
    @SerialName("cloud_sync")
    CLOUD_SYNC("cloud_sync", "自建云同步账号"),

    @SerialName("direct_p2p")
    DIRECT_P2P("direct_p2p", "免服务器 P2P 组网"),

    @SerialName("manual")
    MANUAL("manual", "手动 / 局域网模式"),
    ;

    companion object {
        fun fromJsonValue(raw: String?): NetworkMode {
            val trimmed = raw?.trim().orEmpty()
            if (trimmed.isEmpty()) return MANUAL
            return when {
                trimmed.equals("direct_p2p", ignoreCase = true) ||
                    trimmed.equals("directP2P", ignoreCase = true) ||
                    trimmed.equals("p2p", ignoreCase = true) -> DIRECT_P2P

                trimmed.equals("cloud_sync", ignoreCase = true) ||
                    trimmed.equals("cloudSync", ignoreCase = true) ||
                    trimmed.equals("cloud", ignoreCase = true) -> CLOUD_SYNC

                trimmed.equals("manual", ignoreCase = true) -> MANUAL
                else -> MANUAL
            }
        }

        fun fromInt(value: Int): NetworkMode = when (value) {
            0 -> CLOUD_SYNC
            1 -> DIRECT_P2P
            2 -> MANUAL
            else -> MANUAL
        }

        fun resolveEffective(settings: AppSettings?): NetworkMode {
            if (settings == null) return MANUAL
            if (settings.networkMode != null) return settings.networkMode

            val account = settings.account
            if (account != null &&
                (account.meshConfig != null || account.protectedSessionToken.isNotBlank())
            ) {
                return CLOUD_SYNC
            }

            if (settings.directP2P?.enabled == true) {
                return DIRECT_P2P
            }

            return MANUAL
        }
    }
}

object NetworkModeSerializer : KSerializer<NetworkMode> {
    override val descriptor: SerialDescriptor =
        PrimitiveSerialDescriptor("NetworkMode", PrimitiveKind.STRING)

    override fun serialize(encoder: Encoder, value: NetworkMode) {
        encoder.encodeString(value.jsonValue)
    }

    override fun deserialize(decoder: Decoder): NetworkMode {
        if (decoder is JsonDecoder) {
            val element = decoder.decodeJsonElement()
            if (element is JsonPrimitive) {
                if (element.isString) {
                    return NetworkMode.fromJsonValue(element.content)
                }
                val intVal = element.intOrNull
                if (intVal != null) {
                    return NetworkMode.fromInt(intVal)
                }
            }
            return NetworkMode.MANUAL
        }
        return try {
            NetworkMode.fromJsonValue(decoder.decodeString())
        } catch (_: Exception) {
            NetworkMode.MANUAL
        }
    }
}

@Serializable
data class DirectP2PConfig(
    val enabled: Boolean = false,
    val label: String? = null,
    val networkName: String = "",
    val protectedNetworkSecret: String = "",
    val peerUrls: List<String>? = null,
    val useBuiltinPublicPeers: Boolean = true,
    val routeMode: EasyTierRouteMode = EasyTierRouteMode.AUTO_DIRECT,
    val autoStartWithApp: Boolean = true,
) {
    val hasCredentials: Boolean
        get() = networkName.isNotBlank() && protectedNetworkSecret.isNotBlank()

    fun tryUnprotectNetworkSecret(keyDirectoryOverride: File? = null): String? =
        SecretProtector.tryUnprotect(protectedNetworkSecret, keyDirectoryOverride)
            ?.takeIf { it.isNotEmpty() }

    fun ensureSecretProtected(keyDirectoryOverride: File? = null): DirectP2PConfig {
        if (protectedNetworkSecret.isEmpty() || isAlreadyProtected(protectedNetworkSecret)) {
            return this
        }
        return copy(
            protectedNetworkSecret = SecretProtector.protectCurrentUser(
                protectedNetworkSecret,
                keyDirectoryOverride = keyDirectoryOverride,
            ),
        )
    }

    fun toEasyTierConfig(
        plaintextNetworkSecret: String,
        cachedRemotePublicPeerUrls: Collection<String>? = null,
    ): EasyTierConfig {
        if (plaintextNetworkSecret.isEmpty()) {
            throw RemoteDeskException.ValidationError("组网密钥不能为空。")
        }

        val effectivePeers = PublicRelayCatalog.mergeEffectivePeerUrls(
            useBuiltinPublicPeers = useBuiltinPublicPeers,
            customPeerUrls = peerUrls,
            cachedRemotePublicPeerUrls = cachedRemotePublicPeerUrls,
        )

        val primaryPeer = effectivePeers.getOrElse(0) { "" }
        val fallbackPeer = effectivePeers.getOrNull(1)
        val extraPeers = if (effectivePeers.size > 2) effectivePeers.drop(2) else null

        return EasyTierConfig.validate(
            EasyTierConfig(
                enabled = enabled,
                networkName = networkName,
                networkSecret = plaintextNetworkSecret,
                virtualIpv4 = null,
                autoAssignIpv4 = true,
                peerUrl = primaryPeer,
                fallbackPeerUrl = fallbackPeer,
                peerUrls = extraPeers,
                enableRelayFallback = true,
                autoStartWithApp = autoStartWithApp,
                routeMode = routeMode,
            ),
        )
    }

    companion object {
        fun createProtected(
            networkName: String,
            plaintextNetworkSecret: String,
            label: String? = null,
            peerUrls: List<String>? = null,
            useBuiltinPublicPeers: Boolean = true,
            routeMode: EasyTierRouteMode = EasyTierRouteMode.AUTO_DIRECT,
            enabled: Boolean = true,
            autoStartWithApp: Boolean = true,
            keyDirectoryOverride: File? = null,
        ): DirectP2PConfig {
            DirectP2PInviteUri.validateStrength(networkName, plaintextNetworkSecret)
            val normalizedLabel = DirectP2PInviteUri.normalizeLabel(label)
            val normalizedPeers = normalizePeerUrls(peerUrls)

            return DirectP2PConfig(
                enabled = enabled,
                label = normalizedLabel,
                networkName = networkName,
                protectedNetworkSecret = SecretProtector.protectCurrentUser(
                    plaintextNetworkSecret,
                    keyDirectoryOverride = keyDirectoryOverride,
                ),
                peerUrls = normalizedPeers.takeIf { it.isNotEmpty() },
                useBuiltinPublicPeers = useBuiltinPublicPeers,
                routeMode = routeMode,
                autoStartWithApp = autoStartWithApp,
            )
        }

        internal fun normalizePeerUrls(peerUrls: Iterable<String>?): List<String> {
            if (peerUrls == null) return emptyList()
            val result = mutableListOf<String>()
            val seen = HashSet<String>()
            for (raw in peerUrls) {
                if (raw.isEmpty()) continue
                val validated = EasyTierConfig.validatePeerUrl(raw)
                if (validated.isNotEmpty() && seen.add(validated.lowercase())) {
                    result.add(validated)
                }
            }
            return result
        }

        internal fun isAlreadyProtected(value: String): Boolean =
            value.startsWith("aks-v1:") ||
                value.startsWith("dpapi-u:") ||
                value.startsWith("dpapi-m:") ||
                value.startsWith("aesgcm-u:") ||
                value.startsWith("aesgcm-m:") ||
                value.startsWith("plain:")
    }
}

@Serializable
data class DirectP2PCachedDevice(
    val deviceKey: String = "",
    val deviceName: String = "",
    val lastVirtualIpv4: String? = null,
    val lastSeenUtc: Long = 0L,
    val sunshinePort: Int = 47989,
    val agentPort: Int = AgentIpcConstants.DEFAULT_AGENT_PORT,
    val securityPinRequired: Boolean = false,
    val supportsLiteConsole: Boolean = false,
    val agentVersion: String? = null,
    val hardwareSummary: String? = null,
)

/**
 * Pure-stdlib RFC 5869 HKDF-SHA256 key deriver matching Phase 1 C# DirectP2PKeyDeriver byte-for-byte.
 */
object DirectP2PKeyDeriver {
    const val SALT_PREFIX = "remotedesk:p2p:salt:v1:"
    const val INFO_STRING = "remotedesk-p2p-agent-auth-v1"
    const val DERIVED_KEY_BYTES = 32
    private const val HMAC_ALGORITHM = "HmacSHA256"
    private const val HASH_LEN = 32

    /**
     * Derives the 64-char lowercase hex AgentAuthKey using RFC 5869 HKDF-SHA256:
     * IKM  = UTF8(networkSecret)
     * Salt = UTF8("remotedesk:p2p:salt:v1:" + networkName)
     * Info = UTF8("remotedesk-p2p-agent-auth-v1")
     * Output = 32 bytes -> 64 lowercase hex chars.
     */
    fun deriveAgentAuthKey(networkName: String, networkSecret: String): String {
        if (networkName.isBlank()) {
            throw RemoteDeskException.ValidationError("组网名称不能为空。")
        }
        if (networkSecret.isBlank()) {
            throw RemoteDeskException.ValidationError("组网密钥不能为空。")
        }

        val ikm = networkSecret.toByteArray(Charsets.UTF_8)
        val salt = (SALT_PREFIX + networkName).toByteArray(Charsets.UTF_8)
        val info = INFO_STRING.toByteArray(Charsets.UTF_8)

        val derived = hkdfSha256(ikm = ikm, salt = salt, info = info, outputLength = DERIVED_KEY_BYTES)
        return CryptoHexHelpers.toLowerHex(derived)
    }

    internal fun hkdfSha256(
        ikm: ByteArray,
        salt: ByteArray,
        info: ByteArray,
        outputLength: Int,
    ): ByteArray {
        require(outputLength in 1..(255 * HASH_LEN)) { "Invalid HKDF output length: $outputLength" }
        val effectiveSalt = if (salt.isEmpty()) ByteArray(HASH_LEN) else salt
        // Step 1: HKDF-Extract(salt, IKM) -> PRK
        val prk = hmacSha256(key = effectiveSalt, data = ikm)

        // Step 2: HKDF-Expand(PRK, info, L) -> OKM
        val n = (outputLength + HASH_LEN - 1) / HASH_LEN
        val okm = ByteArray(outputLength)
        var tPrev = ByteArray(0)
        var offset = 0
        for (counter in 1..n) {
            val mac = Mac.getInstance(HMAC_ALGORITHM)
            mac.init(SecretKeySpec(prk, HMAC_ALGORITHM))
            if (tPrev.isNotEmpty()) {
                mac.update(tPrev)
            }
            if (info.isNotEmpty()) {
                mac.update(info)
            }
            mac.update(counter.toByte())
            tPrev = mac.doFinal()
            val copyLen = minOf(tPrev.size, outputLength - offset)
            System.arraycopy(tPrev, 0, okm, offset, copyLen)
            offset += copyLen
        }
        return okm
    }

    private fun hmacSha256(key: ByteArray, data: ByteArray): ByteArray {
        val mac = Mac.getInstance(HMAC_ALGORITHM)
        mac.init(SecretKeySpec(key, HMAC_ALGORITHM))
        return mac.doFinal(data)
    }
}

data class DirectP2PInvitePayload(
    val version: Int,
    val networkName: String,
    val networkSecret: String,
    val peerUrls: List<String> = emptyList(),
    val label: String? = null,
)

data class DirectP2PInviteParseResult(
    val ok: Boolean,
    val payload: DirectP2PInvitePayload? = null,
    val error: String? = null,
)

object DirectP2PInviteUri {
    const val URI_PREFIX = "remotedesk://p2p/v1/"
    const val CURRENT_VERSION = 1
    const val MIN_NETWORK_NAME_LENGTH = 10
    const val MIN_NETWORK_SECRET_LENGTH = 16
    const val MAX_LABEL_LENGTH = 32
    const val GENERATED_NAME_RANDOM_BYTES = 8
    const val GENERATED_SECRET_LENGTH = 32
    private const val MAX_URI_LENGTH = 4096
    private const val MIN_DISTINCT_CHARACTERS = 4

    private const val SECRET_UPPER_CHARS = "ABCDEFGHIJKLMNOPQRSTUVWXYZ"
    private const val SECRET_LOWER_CHARS = "abcdefghijklmnopqrstuvwxyz"
    private const val SECRET_DIGIT_CHARS = "0123456789"
    private const val SECRET_ALPHABET = SECRET_UPPER_CHARS + SECRET_LOWER_CHARS + SECRET_DIGIT_CHARS

    private val secureRandom = SecureRandom()

    @OptIn(ExperimentalSerializationApi::class)
    private val compactJson = Json {
        prettyPrint = false
        explicitNulls = false
        encodeDefaults = false
        ignoreUnknownKeys = true
    }

    private val weakNetworkNames: Set<String> = setOf(
        "test",
        "testing",
        "home",
        "default",
        "remotedesk",
        "easytier",
        "admin",
        "root",
        "guest",
        "public",
        "private",
        "network",
        "mynetwork",
        "my-network",
        "remotedesk-p2p",
        "remotedesk-test",
        "remotedesk-home",
        "remotedesk-default",
        "easytier-default",
        "easytier-test",
        "1234567890",
        "0123456789",
        "abcdefghij",
        "qwertyuiop",
    )

    @Serializable
    private data class WireInviteDto(
        @SerialName("v") val version: Int = 0,
        @SerialName("n") val networkName: String? = null,
        @SerialName("s") val networkSecret: String? = null,
        @SerialName("p") val peerUrls: List<String>? = null,
        @SerialName("l") val label: String? = null,
    )

    fun generateNetworkName(): String {
        val randomBytes = ByteArray(GENERATED_NAME_RANDOM_BYTES)
        secureRandom.nextBytes(randomBytes)
        return "rdp2p-" + CryptoHexHelpers.toLowerHex(randomBytes)
    }

    fun generateNetworkSecret(): String {
        val chars = CharArray(GENERATED_SECRET_LENGTH)
        // Guarantee at least one uppercase, lowercase, and digit character.
        chars[0] = SECRET_UPPER_CHARS[secureRandom.nextInt(SECRET_UPPER_CHARS.length)]
        chars[1] = SECRET_LOWER_CHARS[secureRandom.nextInt(SECRET_LOWER_CHARS.length)]
        chars[2] = SECRET_DIGIT_CHARS[secureRandom.nextInt(SECRET_DIGIT_CHARS.length)]

        for (i in 3 until chars.size) {
            chars[i] = SECRET_ALPHABET[secureRandom.nextInt(SECRET_ALPHABET.length)]
        }

        // Fisher-Yates shuffle using CSPRNG.
        for (i in chars.size - 1 downTo 1) {
            val j = secureRandom.nextInt(i + 1)
            val tmp = chars[i]
            chars[i] = chars[j]
            chars[j] = tmp
        }

        return String(chars)
    }

    fun generate(
        label: String? = null,
        peerUrls: List<String>? = null,
    ): DirectP2PInvitePayload {
        val normalizedLabel = normalizeLabel(label)
        val normalizedPeers = validateAndDeduplicatePeerUrls(peerUrls)
        return DirectP2PInvitePayload(
            version = CURRENT_VERSION,
            networkName = generateNetworkName(),
            networkSecret = generateNetworkSecret(),
            peerUrls = normalizedPeers,
            label = normalizedLabel,
        )
    }

    fun format(payload: DirectP2PInvitePayload): String {
        if (payload.version != CURRENT_VERSION) {
            throw RemoteDeskException.ValidationError(
                "不支持的组网口令版本：v${payload.version}（仅支持 v$CURRENT_VERSION）。",
            )
        }

        validateStrength(payload.networkName, payload.networkSecret)
        val normalizedLabel = normalizeLabel(payload.label)
        val normalizedPeers = validateAndDeduplicatePeerUrls(payload.peerUrls)

        val wire = WireInviteDto(
            version = CURRENT_VERSION,
            networkName = payload.networkName,
            networkSecret = payload.networkSecret,
            peerUrls = normalizedPeers.takeIf { it.isNotEmpty() },
            label = normalizedLabel,
        )

        val jsonBytes = compactJson.encodeToString(wire).toByteArray(Charsets.UTF_8)
        val encoded = base64UrlEncode(jsonBytes)
        return URI_PREFIX + encoded
    }

    fun format(
        config: DirectP2PConfig,
        plaintextNetworkSecret: String,
        includeCustomPeers: Boolean = true,
    ): String {
        val payload = DirectP2PInvitePayload(
            version = CURRENT_VERSION,
            networkName = config.networkName,
            networkSecret = plaintextNetworkSecret,
            peerUrls = if (includeCustomPeers && config.peerUrls != null) config.peerUrls else emptyList(),
            label = config.label,
        )
        return format(payload)
    }

    fun parse(uri: String): DirectP2PInvitePayload {
        val res = tryParse(uri)
        if (!res.ok || res.payload == null) {
            throw RemoteDeskException.ValidationError(res.error ?: "组网口令格式无效。")
        }
        return res.payload
    }

    fun tryParse(uri: String?): DirectP2PInviteParseResult {
        if (uri.isNullOrBlank()) {
            return DirectP2PInviteParseResult(false, error = "请输入组网口令（remotedesk://p2p/v1/...）。")
        }

        val trimmed = uri.trim()
        if (trimmed.length > MAX_URI_LENGTH) {
            return DirectP2PInviteParseResult(false, error = "组网口令过长，请确认粘贴内容完整且无多余文本。")
        }

        if (trimmed.any { it.isISOControl() || it.isWhitespace() }) {
            return DirectP2PInviteParseResult(false, error = "组网口令不能包含空白或控制字符。")
        }

        if (!trimmed.startsWith(URI_PREFIX, ignoreCase = true)) {
            return DirectP2PInviteParseResult(false, error = "组网口令必须以 \"$URI_PREFIX\" 开头。")
        }

        val encodedPart = trimmed.substring(URI_PREFIX.length)
        if (encodedPart.isEmpty()) {
            return DirectP2PInviteParseResult(false, error = "组网口令缺少数据载荷。")
        }

        val jsonBytes = tryBase64UrlDecode(encodedPart)
            ?: return DirectP2PInviteParseResult(false, error = "组网口令编码损坏（无效的 Base64Url 数据）。")

        val wire = try {
            compactJson.decodeFromString<WireInviteDto>(String(jsonBytes, Charsets.UTF_8))
        } catch (_: Exception) {
            return DirectP2PInviteParseResult(false, error = "组网口令载荷不是有效的 JSON 格式。")
        }

        if (wire.version != CURRENT_VERSION) {
            return DirectP2PInviteParseResult(
                false,
                error = "不支持的组网口令版本：v${wire.version}（请升级客户端后重试）。",
            )
        }

        val strengthError = validateStrengthError(wire.networkName, wire.networkSecret)
        if (strengthError != null) {
            return DirectP2PInviteParseResult(false, error = strengthError)
        }

        val normalizedLabel = try {
            normalizeLabel(wire.label)
        } catch (e: Exception) {
            return DirectP2PInviteParseResult(false, error = e.message ?: "组网备注无效。")
        }

        val normalizedPeers = try {
            validateAndDeduplicatePeerUrls(wire.peerUrls)
        } catch (e: Exception) {
            return DirectP2PInviteParseResult(
                false,
                error = "组网口令中的引导节点地址无效：${e.message ?: "格式错误"}",
            )
        }

        return DirectP2PInviteParseResult(
            ok = true,
            payload = DirectP2PInvitePayload(
                version = wire.version,
                networkName = wire.networkName!!,
                networkSecret = wire.networkSecret!!,
                peerUrls = normalizedPeers,
                label = normalizedLabel,
            ),
        )
    }

    fun validateStrength(networkName: String?, networkSecret: String?) {
        val error = validateStrengthError(networkName, networkSecret)
        if (error != null) {
            throw RemoteDeskException.ValidationError(error)
        }
    }

    fun validateStrengthError(networkName: String?, networkSecret: String?): String? {
        try {
            EasyTierConfig.validateNetworkToken(networkName)
        } catch (e: Exception) {
            return e.message ?: "组网名称无效。"
        }

        try {
            EasyTierConfig.validateNetworkToken(networkSecret)
        } catch (e: Exception) {
            return e.message ?: "组网密钥无效。"
        }

        val name = networkName!!
        val secret = networkSecret!!

        if (name.length < MIN_NETWORK_NAME_LENGTH) {
            return "免服务器公共节点模式下，组网名称至少需要 $MIN_NETWORK_NAME_LENGTH 个字符以防止撞车。"
        }

        if (isWeakNetworkName(name)) {
            return "组网名称过于简单或为常见弱名称，请使用随机生成或更复杂的名称以防止公共节点蹭网。"
        }

        if (secret.length < MIN_NETWORK_SECRET_LENGTH) {
            return "免服务器公共节点模式下，组网密钥至少需要 $MIN_NETWORK_SECRET_LENGTH 个字符。"
        }

        if (countCharacterClasses(secret) < 2) {
            return "组网密钥需至少包含两类字符（大写字母、小写字母、数字或允许的符号）。"
        }

        if (countDistinctCharacters(secret) < MIN_DISTINCT_CHARACTERS) {
            return "组网密钥重复字符过多，强度不足，请使用更高随机性的密钥。"
        }

        return null
    }

    fun normalizeLabel(label: String?): String? {
        if (label.isNullOrBlank()) return null
        val trimmed = label.trim()
        if (trimmed.any { it.isISOControl() }) {
            throw RemoteDeskException.ValidationError("组网备注不能包含控制字符。")
        }
        if (trimmed.length > MAX_LABEL_LENGTH) {
            throw RemoteDeskException.ValidationError("组网备注长度不能超过 $MAX_LABEL_LENGTH 个字符。")
        }
        return trimmed
    }

    fun maskForDisplay(uri: String?): String {
        if (uri.isNullOrBlank()) return ""
        val trimmed = uri.trim()
        if (!trimmed.startsWith(URI_PREFIX, ignoreCase = true)) {
            return "••••••••"
        }
        val body = trimmed.substring(URI_PREFIX.length)
        if (body.length <= 10) {
            return "${URI_PREFIX}••••••••"
        }
        return "${URI_PREFIX}${body.take(6)}••••••••${body.takeLast(4)}"
    }

    private fun isWeakNetworkName(name: String): Boolean {
        val lowerName = name.lowercase()
        if (lowerName in weakNetworkNames) return true

        val effectiveBody = if (name.startsWith("rdp2p-", ignoreCase = true)) {
            name.substring(6)
        } else {
            name
        }

        if (effectiveBody.isNotEmpty() && effectiveBody.lowercase() in weakNetworkNames) {
            return true
        }

        if (countDistinctCharacters(effectiveBody) < MIN_DISTINCT_CHARACTERS) {
            return true
        }

        return false
    }

    private fun countCharacterClasses(value: String): Int {
        var hasLower = false
        var hasUpper = false
        var hasDigit = false
        var hasSymbol = false

        for (ch in value) {
            when {
                ch in 'a'..'z' -> hasLower = true
                ch in 'A'..'Z' -> hasUpper = true
                ch in '0'..'9' -> hasDigit = true
                else -> hasSymbol = true
            }
        }

        var count = 0
        if (hasLower) count++
        if (hasUpper) count++
        if (hasDigit) count++
        if (hasSymbol) count++
        return count
    }

    private fun countDistinctCharacters(value: String): Int {
        if (value.isEmpty()) return 0
        val seen = HashSet<Char>()
        for (ch in value) {
            seen.add(ch)
        }
        return seen.size
    }

    private fun validateAndDeduplicatePeerUrls(peerUrls: List<String>?): List<String> {
        if (peerUrls.isNullOrEmpty()) return emptyList()
        val result = mutableListOf<String>()
        val seen = HashSet<String>()
        for (raw in peerUrls) {
            if (raw.isEmpty()) continue
            val validated = EasyTierConfig.validatePeerUrl(raw)
            if (validated.isNotEmpty() &&
                seen.add(validated.lowercase()) &&
                result.size < EasyTierConfig.MAX_EFFECTIVE_PEER_URLS
            ) {
                result.add(validated)
            }
        }
        return result
    }

    private fun base64UrlEncode(bytes: ByteArray): String =
        Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)

    private fun tryBase64UrlDecode(encoded: String): ByteArray? {
        if (encoded.isEmpty()) return null
        for (ch in encoded) {
            val valid = (ch in 'A'..'Z') || (ch in 'a'..'z') || (ch in '0'..'9') || ch == '-' || ch == '_'
            if (!valid) return null
        }
        val remainder = encoded.length % 4
        if (remainder == 1) return null

        val padded = when (remainder) {
            2 -> "$encoded=="
            3 -> "$encoded="
            else -> encoded
        }
        return try {
            val decoded = Base64.getUrlDecoder().decode(padded)
            if (decoded.isEmpty()) null else decoded
        } catch (_: IllegalArgumentException) {
            null
        }
    }
}

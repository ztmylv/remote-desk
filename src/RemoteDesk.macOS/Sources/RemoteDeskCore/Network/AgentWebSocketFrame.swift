import Foundation
import CryptoKit

public enum AgentWebSocketOpcode: UInt8, Equatable, Sendable {
    case continuation = 0x0
    case text = 0x1
    case binary = 0x2
    case close = 0x8
    case ping = 0x9
    case pong = 0xA
}

public struct AgentWebSocketMessage: Equatable, Sendable {
    public let opcode: AgentWebSocketOpcode
    public let payload: Data

    public init(opcode: AgentWebSocketOpcode, payload: Data) {
        self.opcode = opcode
        self.payload = payload
    }
}

public enum AgentWebSocketFrameError: Error, LocalizedError, Equatable, Sendable {
    case unmaskedClientFrame
    case invalidOpcode(UInt8)
    case payloadTooLarge(Int)
    case unexpectedContinuation
    case incompleteFrame

    public var errorDescription: String? {
        switch self {
        case .unmaskedClientFrame:
            return "RFC 6455 client frame MUST be masked."
        case .invalidOpcode(let raw):
            return "Unsupported WebSocket opcode: \(raw)"
        case .payloadTooLarge(let limit):
            return "WebSocket frame exceeds limit (\(limit) bytes)."
        case .unexpectedContinuation:
            return "Unexpected WebSocket continuation frame."
        case .incompleteFrame:
            return "Unexpected EOF while reading WebSocket frame."
        }
    }
}

/// Minimal RFC 6455 WebSocket upgrade and frame codec over raw POSIX sockets
/// for `AgentPeerServer` (`GET /agent/v1/terminal/ws`).
public enum AgentWebSocketFrame {
    public static let webSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"
    public static let defaultMaxMessageBytes = 256 * 1024 // 256 KiB

    public static func computeAcceptKey(_ secWebSocketKey: String) -> String {
        let trimmed = secWebSocketKey.trimmingCharacters(in: .whitespacesAndNewlines)
        let combined = Data((trimmed + webSocketGuid).utf8)
        let digest = Insecure.SHA1.hash(data: combined)
        return Data(digest).base64EncodedString()
    }

    /// Validates WebSocket HTTP/1.1 upgrade headers (expects lowercased header keys, or case-insensitive lookup).
    /// Returns the trimmed `Sec-WebSocket-Key` on success.
    public static func validateUpgradeHeaders(_ headers: [String: String]) -> String? {
        func headerValue(_ target: String) -> String? {
            if let direct = headers[target] { return direct }
            let lower = target.lowercased()
            if let lowerVal = headers[lower] { return lowerVal }
            return headers.first(where: { $0.key.caseInsensitiveCompare(target) == .orderedSame })?.value
        }

        guard let upgrade = headerValue("Upgrade"),
              upgrade.lowercased().contains("websocket") else {
            return nil
        }

        guard let connection = headerValue("Connection"),
              connection.lowercased().contains("upgrade") else {
            return nil
        }

        guard let key = headerValue("Sec-WebSocket-Key")?.trimmingCharacters(in: .whitespacesAndNewlines),
              !key.isEmpty else {
            return nil
        }

        if let version = headerValue("Sec-WebSocket-Version")?.trimmingCharacters(in: .whitespacesAndNewlines),
           !version.isEmpty,
           version != "13" {
            return nil
        }

        return key
    }

    public static func buildUpgradeResponse(secWebSocketKey: String) -> Data {
        let accept = computeAcceptKey(secWebSocketKey)
        let raw = "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Accept: \(accept)\r\n\r\n"
        return Data(raw.utf8)
    }

    public static func buildFrame(
        opcode: AgentWebSocketOpcode,
        payload: Data,
        mask: Bool = false,
        fin: Bool = true
    ) -> Data {
        let len = payload.count
        var out = Data()
        out.reserveCapacity(len + 14)

        let b0: UInt8 = (fin ? 0x80 : 0x00) | (opcode.rawValue & 0x0F)
        out.append(b0)

        let maskBit: UInt8 = mask ? 0x80 : 0x00
        if len < 126 {
            out.append(maskBit | UInt8(len))
        } else if len <= Int(UInt16.max) {
            out.append(maskBit | 126)
            var be16 = UInt16(len).bigEndian
            withUnsafeBytes(of: &be16) { out.append(contentsOf: $0) }
        } else {
            out.append(maskBit | 127)
            var be64 = UInt64(len).bigEndian
            withUnsafeBytes(of: &be64) { out.append(contentsOf: $0) }
        }

        if mask {
            let maskKey = CryptoHexHelpers.randomBytes(4)
            out.append(maskKey)
            let keyBytes = Array(maskKey)
            var masked = Data(count: len)
            payload.withUnsafeBytes { src in
                masked.withUnsafeMutableBytes { dst in
                    guard let s = src.bindMemory(to: UInt8.self).baseAddress,
                          let d = dst.bindMemory(to: UInt8.self).baseAddress else { return }
                    for i in 0..<len {
                        d[i] = s[i] ^ keyBytes[i & 3]
                    }
                }
            }
            out.append(masked)
        } else if !payload.isEmpty {
            out.append(payload)
        }

        return out
    }

    public static func buildTextFrame(_ text: String, mask: Bool = false) -> Data {
        buildFrame(opcode: .text, payload: Data(text.utf8), mask: mask)
    }

    public static func buildCloseFrame(code: UInt16 = 1000, reason: String = "", mask: Bool = false) -> Data {
        var payload = Data()
        var beCode = code.bigEndian
        withUnsafeBytes(of: &beCode) { payload.append(contentsOf: $0) }
        if !reason.isEmpty {
            payload.append(Data(reason.utf8).prefix(123))
        }
        return buildFrame(opcode: .close, payload: payload, mask: mask)
    }

    /// Reads one complete WebSocket message (reassembling fragmented data frames).
    /// Returns `nil` on clean EOF before a frame header starts.
    public static func readMessage(
        readExact: (Int) -> Data?,
        requireMasked: Bool,
        maxMessageBytes: Int = defaultMaxMessageBytes
    ) throws -> AgentWebSocketMessage? {
        var fragmentedOpcode: AgentWebSocketOpcode? = nil
        var fragmentedBuffer = Data()

        while true {
            guard let header = readExact(2) else {
                return fragmentedOpcode == nil ? nil : throwIncomplete()
            }
            guard header.count == 2 else {
                throw AgentWebSocketFrameError.incompleteFrame
            }

            let h0 = header[header.startIndex]
            let h1 = header[header.startIndex.advanced(by: 1)]
            let fin = (h0 & 0x80) != 0
            let rawOp = h0 & 0x0F
            guard let opcode = AgentWebSocketOpcode(rawValue: rawOp) else {
                throw AgentWebSocketFrameError.invalidOpcode(rawOp)
            }

            let masked = (h1 & 0x80) != 0
            var payloadLen = UInt64(h1 & 0x7F)

            if requireMasked && !masked {
                throw AgentWebSocketFrameError.unmaskedClientFrame
            }

            if payloadLen == 126 {
                guard let ext = readExact(2), ext.count == 2 else {
                    throw AgentWebSocketFrameError.incompleteFrame
                }
                let hi = UInt16(ext[ext.startIndex]) << 8
                let lo = UInt16(ext[ext.startIndex.advanced(by: 1)])
                payloadLen = UInt64(hi | lo)
            } else if payloadLen == 127 {
                guard let ext = readExact(8), ext.count == 8 else {
                    throw AgentWebSocketFrameError.incompleteFrame
                }
                var val: UInt64 = 0
                for i in 0..<8 {
                    val = (val << 8) | UInt64(ext[ext.startIndex.advanced(by: i)])
                }
                payloadLen = val
            }

            if payloadLen > UInt64(maxMessageBytes) {
                throw AgentWebSocketFrameError.payloadTooLarge(maxMessageBytes)
            }

            var maskKey: [UInt8] = []
            if masked {
                guard let keyData = readExact(4), keyData.count == 4 else {
                    throw AgentWebSocketFrameError.incompleteFrame
                }
                maskKey = Array(keyData)
            }

            var payload: Data
            if payloadLen > 0 {
                guard let rawPayload = readExact(Int(payloadLen)), rawPayload.count == Int(payloadLen) else {
                    throw AgentWebSocketFrameError.incompleteFrame
                }
                payload = rawPayload
            } else {
                payload = Data()
            }

            if masked && !payload.isEmpty {
                payload.withUnsafeMutableBytes { buf in
                    guard let ptr = buf.bindMemory(to: UInt8.self).baseAddress else { return }
                    for i in 0..<buf.count {
                        ptr[i] ^= maskKey[i & 3]
                    }
                }
            }

            // Control frames (Close, Ping, Pong) are never fragmented and may appear mid-stream.
            if opcode.rawValue >= 0x8 {
                return AgentWebSocketMessage(opcode: opcode, payload: payload)
            }

            if opcode == .continuation {
                guard let activeOpcode = fragmentedOpcode else {
                    throw AgentWebSocketFrameError.unexpectedContinuation
                }
                if fragmentedBuffer.count + payload.count > maxMessageBytes {
                    throw AgentWebSocketFrameError.payloadTooLarge(maxMessageBytes)
                }
                fragmentedBuffer.append(payload)
                if fin {
                    return AgentWebSocketMessage(opcode: activeOpcode, payload: fragmentedBuffer)
                }
                continue
            }

            if fin {
                return AgentWebSocketMessage(opcode: opcode, payload: payload)
            }

            fragmentedOpcode = opcode
            fragmentedBuffer = payload
        }
    }

    private static func throwIncomplete() throws -> AgentWebSocketMessage? {
        throw AgentWebSocketFrameError.incompleteFrame
    }
}

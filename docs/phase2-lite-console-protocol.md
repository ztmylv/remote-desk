# RemoteDesk Phase 2 (`v2.4`) Lite Console & Live Dashboard Wire Protocol

> Canonical cross-platform wire specification for **Windows, Ubuntu/Linux, macOS, iOS, Android**, and **`server/sync`**.
> Every path, HTTP method, header, query parameter, JSON field name (camelCase), status code, error code, and WebSocket message frame defined below is normative.

---

## 1. Compatibility & Security Principles

1. **Backward Compatibility**:
   - All newly added fields on existing Sync Server (`POST /api/v1/devices/checkin`, `GET /api/v1/devices`, `GET /api/v1/health`) and Agent (`GET /agent/v1/info`) payloads are **optional/nullable**.
   - Older clients omitting `hardwareMetrics` MUST continue to work with v2.4 Sync Servers.
   - Older hosts returning `404 Not Found` on new `/agent/v1/*` routes or omitting `supportsLiteConsole` MUST be treated as **"unsupported (legacy host)"**, distinct from **"disabled by host toggle"**.
   - Legacy `POST /agent/v1/files/upload` (single-request upload up to 200 MB) MUST remain 100% intact.
2. **Transport & HMAC Authentication (`TCP 47999`)**:
   - All Agent endpoints reuse `AgentHmacAuth` (HMAC-SHA256 with the account's shared `agentAuthKey`, ±60 s clock skew, one-time nonce replay protection).
   - Canonical string to sign:
     ```
     {UPPER_METHOD}\n{PATH_WITHOUT_QUERY}\n{UNIX_TIMESTAMP_SECONDS}\n{NONCE}\n{LOWERCASE_BODY_SHA256_HEX}
     ```
   - **Important**: Always sign `PATH_WITHOUT_QUERY` (e.g. `/agent/v1/files/list`, `/agent/v1/preview/thumbnail`, `/agent/v1/files/upload/chunk`, `/agent/v1/files/download`, `/agent/v1/terminal/ws`). Query parameters are NOT part of the signed path.
   - For requests with an empty body (`GET`, WebSocket upgrade, etc.), `LOWERCASE_BODY_SHA256_HEX` is the SHA-256 of 0 bytes:
     `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855`.
   - Standard HMAC headers:
     - `X-RD-Timestamp`: Unix timestamp in seconds (ASCII integer)
     - `X-RD-Nonce`: 8–64 char random nonce
     - `X-RD-Signature`: 64-char lowercase hex HMAC-SHA256
3. **Least-Privilege Execution Boundary**:
   - Daemon services (`LocalSystem` on Windows, `root`/systemd on Linux, `launchd` on macOS) perform HMAC validation, toggle/PIN gating, chunk staging, and IPC forwarding only.
   - All user-visible operations (thumbnail capture, directory listing, file placement/read, process enumeration/termination, PTY/ConPTY terminal spawning) MUST execute in the **interactive logged-in desktop user context** via the Session Bridge (`InteractiveSessionBridge` / `LinuxSessionBridgeServer`).

---

## 2. Sync Server Hardware Metrics Radar (`server/sync`)

### 2.1 Health Capability Flag
`GET /api/v1/health` adds optional boolean:
```json
{
  "ok": true,
  "version": "1.2.0",
  "registrationMode": "invite",
  "supportsControllerNodes": true,
  "supportsHardwareMetrics": true
}
```

### 2.2 `hardwareMetrics` Object Schema
Optional camelCase field `hardwareMetrics` on:
- Request body of `POST /api/v1/devices/checkin` (and `POST /api/v1/controllers/checkin`)
- Every device object returned by `POST /api/v1/devices/checkin` and `GET /api/v1/devices`

When unavailable or omitted by legacy clients, omit the field or emit `null`.

| Field | JSON Type | Constraints | Notes |
| --- | --- | --- | --- |
| `cpuPercent` | `number?` (double) | `[0.0, 100.0]` | Total host CPU utilization % |
| `memoryUsedMb` | `integer?` (int64) | `>= 0` | Used physical RAM in MiB |
| `memoryTotalMb` | `integer?` (int64) | `>= 0` | Total physical RAM in MiB |
| `memoryPercent` | `number?` (double) | `[0.0, 100.0]` | RAM utilization % |
| `gpuPercent` | `number?` (double) | `[0.0, 100.0]` | Primary GPU core utilization % |
| `gpuMemoryUsedMb` | `integer?` (int64) | `>= 0` | Used VRAM in MiB |
| `gpuMemoryTotalMb` | `integer?` (int64) | `>= 0` | Total VRAM in MiB |
| `gpuTempC` | `number?` (double) | `[-50.0, 200.0]` | Primary GPU temperature in °C |
| `gpuName` | `string?` | Max 128 chars, no control chars | Primary GPU display name |
| `sampledAtUtc` | `integer?` (int64) | `>= 0` | Unix epoch seconds when sampled |

---

## 3. Host Capabilities, Explicit Toggles & Status Endpoints

### 3.1 Host Toggle Defaults (`SettingsStore` / `AgentConfigDocument`)

| Setting Field (camelCase) | Type | Default | Description |
| --- | --- | --- | --- |
| `liteConsoleFilesEnabled` | `bool` | `true` | Enables `/agent/v1/files/list`, chunked upload, and download |
| `liteConsoleProcessesEnabled` | `bool` | `true` | Enables `/agent/v1/processes` and `/agent/v1/processes/kill` |
| `liteConsoleTerminalEnabled` | `bool` | **`false`** | **Explicit opt-in only.** Enables `/agent/v1/terminal/ws` |
| `liveThumbnailEnabled` | `bool` | `true` | Enables `/agent/v1/preview/thumbnail` when privacy/lock allows |

### 3.2 `GET /agent/v1/info` and `GET /agent/v1/status`
Both routes are supported and return the identical `200 OK` JSON object (`AgentPeerInfoDto`) with backward-compatible optional fields:

```json
{
  "deviceKey": "dev-abc123",
  "hostname": "WORKSTATION",
  "sunshineReady": true,
  "sunshinePort": 47989,
  "securityPinRequired": true,
  "agentVersion": "2.4.0",
  "isBeingControlled": false,
  "isControllingOther": false,
  "controlledByName": null,
  "supportsLiteConsole": true,
  "liteConsoleFilesEnabled": true,
  "liteConsoleProcessesEnabled": true,
  "liteConsoleTerminalEnabled": false,
  "liveThumbnailEnabled": true,
  "consolePinRequired": true
}
```

- `supportsLiteConsole`: `true` on v2.4+ hosts; `null`/absent on older hosts.
- `consolePinRequired`: derived from `securityPinRequired` (true whenever the host has an independent Security PIN configured).

---

## 4. Console Security PIN Session Gate

Whenever `securityPinRequired == true` on the host, all **Files**, **Processes**, and **Terminal** Lite Console endpoints require a valid short-lived, device-bound Console Token.
(`GET /agent/v1/info`, `GET /agent/v1/status`, `GET /agent/v1/metrics`, `GET /agent/v1/preview/thumbnail`, and legacy `POST /agent/v1/files/upload` do NOT require a Console Token; they remain protected by HMAC auth and their own gates.)

### 4.1 `POST /agent/v1/console/auth`
- **Auth**: Standard HMAC headers.
- **Request Body**:
  ```json
  {
    "securityPin": "123456",
    "controllerDeviceKey": "ctrl-device-01",
    "controllerDeviceName": "iPhone 16 Pro"
  }
  ```
- **Responses**:
  - `200 OK` (PIN verified, or host has no PIN configured):
    ```json
    {
      "ok": true,
      "token": "7c9e...64hex-or-base64url...",
      "expiresAtUtc": 1735601800,
      "pinRequired": true
    }
    ```
    - Token TTL: **30 minutes** (1800 s), sliding on each authenticated request, bound to `controllerDeviceKey` and the host's active `securityPinHash` (changing the host PIN immediately invalidates existing tokens).
    - When `securityPinRequired == false`, returns `200 OK` with `ok: true, pinRequired: false, token: null, expiresAtUtc: 0`.
  - `400 Bad Request` (`errorCode: "INVALID_REQUEST"`): missing `controllerDeviceKey` or malformed JSON.
  - `401 Unauthorized` (`errorCode: "CONSOLE_PIN_REQUIRED"`): host requires Security PIN but `securityPin` is empty/missing.
  - `401 Unauthorized` (`errorCode: "INVALID_SECURITY_PIN"`): `securityPin` failed PBKDF2 verification.

### 4.2 Passing the Console Token on Protected Endpoints
- **HTTP requests**:
  - `X-RemoteDesk-Console-Token`: `<token>`
  - `X-RemoteDesk-Device-Key`: `<controllerDeviceKey>` (must match the `controllerDeviceKey` bound at `/agent/v1/console/auth`)
- **WebSocket (`GET /agent/v1/terminal/ws`)**:
  - Accepted via headers (`X-RemoteDesk-Console-Token`, `X-RemoteDesk-Device-Key`) **OR** query parameters (`consoleToken`, `deviceKey`).
- **Rejection Responses (when `securityPinRequired == true`)**:
  - Missing token -> `401 Unauthorized`:
    ```json
    { "ok": false, "errorCode": "CONSOLE_PIN_REQUIRED", "error": "CONSOLE_PIN_REQUIRED", "message": "..." }
    ```
  - Unknown, expired, PIN-rotated, or device-mismatched token -> `401 Unauthorized`:
    ```json
    { "ok": false, "errorCode": "CONSOLE_TOKEN_INVALID", "error": "CONSOLE_TOKEN_INVALID", "message": "..." }
    ```

---

## 5. Live Metrics & Privacy-Gated Live Thumbnail

### 5.1 `GET /agent/v1/metrics`
- **Auth**: Standard HMAC headers (no Console Token required).
- **Response `200 OK`**:
  ```json
  {
    "ok": true,
    "metrics": {
      "cpuPercent": 24.5,
      "memoryUsedMb": 12480,
      "memoryTotalMb": 32768,
      "memoryPercent": 38.1,
      "gpuPercent": 15.0,
      "gpuMemoryUsedMb": 2100,
      "gpuMemoryTotalMb": 12288,
      "gpuTempC": 49.0,
      "gpuName": "NVIDIA GeForce RTX 4070",
      "sampledAtUtc": 1735600000
    }
  }
  ```
- **Errors**: `501 Not Implemented` (`NOT_IMPLEMENTED`) if host backend does not provide metrics.

### 5.2 `GET /agent/v1/preview/thumbnail?maxWidth=480&quality=65`
- **Auth**: Standard HMAC headers (never routed through `server/sync`).
- **Query Params**:
  - `maxWidth` (optional int): default `480`, clamped to `[120, 960]`.
  - `quality` (optional int): default `65`, clamped to `[25, 90]`.
- **Mandatory Privacy Gate**:
  Capture MUST be refused BEFORE touching any screen buffer if any of the following is true:
  1. `liveThumbnailEnabled == false` (`blockedReason: "disabled"`)
  2. Privacy screen is currently active (`blockedReason: "privacy_active"`)
  3. Interactive desktop/workstation is locked (`blockedReason: "desktop_locked"`)
  4. No active interactive user session exists (`blockedReason: "no_user_session"`)
- **Success Response `200 OK`**:
  - `Content-Type: image/jpeg`
  - `Cache-Control: no-store`
  - `X-RemoteDesk-Thumbnail-Width: <int>`
  - `X-RemoteDesk-Thumbnail-Height: <int>`
  - `Content-Length: <bytes>`
  - Body: raw JPEG bytes.
- **Blocked Response `423 Locked`**:
  ```json
  {
    "ok": false,
    "errorCode": "THUMBNAIL_BLOCKED",
    "error": "THUMBNAIL_BLOCKED",
    "blockedReason": "privacy_active",
    "message": "被控端当前处于防窥模式，已拒绝截取实时缩略图。"
  }
  ```
  Allowed `blockedReason` values: `"privacy_active" | "desktop_locked" | "no_user_session" | "disabled"`.
  (Clients SHOULD also gracefully recognize `409 Conflict` with `errorCode: "THUMBNAIL_BLOCKED"` for forward/custom-host tolerance.)

---

## 6. Bidirectional Resumable Chunked File Manager

- **Toggle Gate**: Requires `liteConsoleFilesEnabled == true`, otherwise `403 Forbidden` (`errorCode: "FEATURE_DISABLED"`).
- **PIN Gate**: Requires valid Console Token when `securityPinRequired == true`.
- **Legacy Route**: `POST /agent/v1/files/upload` remains unchanged for older clients.

### 6.1 `GET /agent/v1/files/list?path=...`
- **Query Params**:
  - `path` (optional UTF-8 URL-encoded path): omit or empty to list the logged-in user's default directory (home directory).
- **Response `200 OK`**:
  ```json
  {
    "ok": true,
    "currentPath": "C:\\Users\\Alice",
    "parentPath": "C:\\Users",
    "roots": [
      { "name": "C:\\", "path": "C:\\", "kind": "drive" }
    ],
    "quickLinks": [
      { "name": "Home", "path": "C:\\Users\\Alice", "kind": "home" },
      { "name": "Desktop", "path": "C:\\Users\\Alice\\Desktop", "kind": "desktop" },
      { "name": "Downloads", "path": "C:\\Users\\Alice\\Downloads", "kind": "downloads" }
    ],
    "entries": [
      {
        "name": "Documents",
        "path": "C:\\Users\\Alice\\Documents",
        "isDirectory": true,
        "sizeBytes": 0,
        "modifiedAtUtc": 1735600000,
        "isHidden": false
      }
    ]
  }
  ```
- **Errors**: `400 INVALID_PATH`, `403 ACCESS_DENIED`, `404 PATH_NOT_FOUND`, `501 NOT_IMPLEMENTED`.

### 6.2 `POST /agent/v1/files/upload/init`
- **Request Body**:
  ```json
  {
    "destinationDir": "C:\\Users\\Alice\\Downloads",
    "fileName": "archive.tar.gz",
    "totalBytes": 104857600,
    "sha256": "a3f5...64hex...",
    "chunkSize": 4194304,
    "overwrite": false
  }
  ```
  - `destinationDir`: target directory path (empty/null defaults to host's default upload directory).
  - `fileName`: leaf filename (sanitized via `FileTransferPathHelper.SanitizeFileName`; path traversal and control chars rejected).
  - `totalBytes`: `[0, 68719476736]` (up to 64 GiB).
  - `sha256`: 64-char lowercase hex SHA-256 of the complete file.
  - `chunkSize`: optional, default `4194304` (4 MiB), clamped to `[262144, 4194304]` (256 KiB – 4 MiB).
  - `overwrite`: optional bool, default `false` (when `false`, host auto-renames collisions like `name (1).ext` unless `alreadyExists` matches).
- **Resumable `uploadId`**:
  - Host computes a deterministic `uploadId` from `(normalizedDestinationDir, sanitizedFileName, totalBytes, sha256, chunkSize)` so re-initializing an interrupted transfer returns the existing session and its already-verified `receivedChunkIndices`.
- **Response `200 OK`**:
  ```json
  {
    "ok": true,
    "uploadId": "9d2a1b4c8e7f...",
    "chunkSize": 4194304,
    "totalChunks": 25,
    "receivedChunkIndices": [0, 1, 2],
    "alreadyExists": false
  }
  ```

### 6.3 `PUT /agent/v1/files/upload/chunk?uploadId=...&index=...`
- **Query Params**: `uploadId` (string), `index` (0-based integer `0 <= index < totalChunks`).
- **Headers**:
  - Standard HMAC headers (signing `PUT` + `/agent/v1/files/upload/chunk` + SHA-256 of raw chunk body)
  - `Content-Length`: exact chunk byte length (must equal `chunkSize` for non-final chunks, or remaining bytes for final chunk; `<= 4194304`)
  - `X-RemoteDesk-Chunk-Sha256` (optional, recommended): 64-char lowercase hex SHA-256 of this chunk. When provided, server validates HMAC before disk write and verifies received bytes match.
  - Console Token headers when PIN required.
- **Body**: raw binary chunk bytes (`application/octet-stream`).
- **Response `200 OK`**:
  ```json
  {
    "ok": true,
    "uploadId": "9d2a1b4c8e7f...",
    "index": 3,
    "receivedBytes": 4194304
  }
  ```
- **Errors**: `400 INVALID_CHUNK` / `CHUNK_CHECKSUM_MISMATCH`, `404 UPLOAD_NOT_FOUND`, `413 PAYLOAD_TOO_LARGE`.

### 6.4 `POST /agent/v1/files/upload/commit`
- **Request Body**: `{ "uploadId": "9d2a1b4c8e7f..." }`
- **Server Behavior**:
  1. Verifies all chunk indices `0 .. totalChunks - 1` exist and total size matches `totalBytes`.
  2. Streams/verifies full-file SHA-256 against declared `sha256` using constant-time comparison.
  3. Delegates atomic move/placement into `destinationDir` (with `overwrite` semantics) to the user-context bridge.
  4. Cleans up staging state.
- **Response `200 OK`**:
  ```json
  {
    "ok": true,
    "savedPath": "C:\\Users\\Alice\\Downloads\\archive.tar.gz",
    "fileName": "archive.tar.gz",
    "sizeBytes": 104857600,
    "sha256": "a3f5...64hex..."
  }
  ```
- **Errors**: `404 UPLOAD_NOT_FOUND`, `409 UPLOAD_INCOMPLETE`, `400 CHECKSUM_MISMATCH`, `403 ACCESS_DENIED`.

### 6.5 `GET /agent/v1/files/download?path=...`
- **Query Params**: `path` (required URL-encoded absolute file path).
- **Headers**:
  - Standard HMAC headers (signing `GET` + `/agent/v1/files/download` + empty body SHA-256).
  - Console Token headers when PIN required.
  - Optional `Range: bytes=<start>-<end>` (also supports `bytes=<start>-` and `bytes=-<suffixLength>`).
- **Responses**:
  - Full stream (`200 OK`):
    - `Content-Type: application/octet-stream`
    - `Accept-Ranges: bytes`
    - `Content-Length: <totalBytes>`
    - `X-RemoteDesk-File-Size: <totalBytes>`
    - `Content-Disposition: attachment; filename="<ascii>"; filename*=UTF-8''<uri-escaped>`
  - Partial stream (`206 Partial Content`):
    - `Content-Type: application/octet-stream`
    - `Accept-Ranges: bytes`
    - `Content-Range: bytes <start>-<end>/<totalBytes>`
    - `Content-Length: <end - start + 1>`
    - `X-RemoteDesk-File-Size: <totalBytes>`
    - `Content-Disposition: attachment; ...`
  - Unsatisfiable range (`416 Range Not Satisfiable`):
    - `Content-Range: bytes */<totalBytes>`
    - JSON body `{ "ok": false, "errorCode": "RANGE_NOT_SATISFIABLE", "message": "..." }`
- **Errors**: `400 INVALID_PATH`, `403 ACCESS_DENIED`, `404 FILE_NOT_FOUND`.

---

## 7. Process Manager & Protected Whitelist

- **Toggle Gate**: Requires `liteConsoleProcessesEnabled == true`, otherwise `403 Forbidden` (`errorCode: "FEATURE_DISABLED"`).
- **PIN Gate**: Requires valid Console Token when `securityPinRequired == true`.

### 7.1 `GET /agent/v1/processes`
- **Response `200 OK`**:
  ```json
  {
    "ok": true,
    "processes": [
      {
        "pid": 14520,
        "name": "python.exe",
        "cpuPercent": 32.4,
        "memoryMb": 1420.5,
        "userName": "Alice",
        "isProtected": false,
        "gpuPercent": 18.5,
        "gpuMemoryMb": 1240.0
      }
    ]
  }
  ```
- **Per-Process GPU Fields (Optional / Nullable, Backward-Compatible)**:
  - `gpuPercent` (`number?`, double, range `[0.0, 100.0]`): Per-process GPU utilization percentage. Omitted or `null` when unavailable or returned by older hosts.
  - `gpuMemoryMb` (`number?`, double, `>= 0`): Per-process dedicated GPU memory usage in MB. Omitted or `null` when unavailable or returned by older hosts.
  - Clients MUST tolerate omitted/`null` values on both fields from older hosts or hosts without per-process GPU telemetry.

### 7.2 `POST /agent/v1/processes/kill`
- **Request Body**: `{ "pid": 14520, "force": false }`
- **Protected Process Whitelist** (enforced server-side before delegating kill):
  - Rejects `pid <= 4`, the host agent's own PID, and any process matching `LiteConsolePolicy.IsProtectedProcess(name, pid)`:
    - **RemoteDesk & Engines**: `RemoteDesk`, `RemoteDeskAgent`, `RemoteDesk.Linux`, `RemoteDesk.Agent.Linux`, `RemoteDeskApp`, `remotedesk-agent`, `remotedesk-session-bridge`, `easytier-core`, `easytier-cli`, `easytier`, `sunshine`
    - **Windows Core**: `System`, `Registry`, `Idle`, `System Idle Process`, `Memory Compression`, `Secure System`, `smss`, `csrss`, `wininit`, `winlogon`, `services`, `lsass`, `lsaiso`, `svchost`, `dwm`, `explorer`, `fontdrvhost`, `sihost`, `ctfmon`, `taskhostw`, `runtimebroker`, `dllhost`, `conhost`, `wudfhost`, `audiodg`, `spoolsv`, `msmpeng`, `securityhealthservice`, `nissrv`, `searchindexer`, `wmiprvse`, `logonui`, `userinit`, `lsm`
    - **Linux Core**: `systemd`, `init`, `kthreadd`, `systemd-journald`, `systemd-udevd`, `systemd-logind`, `systemd-resolved`, `systemd-networkd`, `dbus-daemon`, `dbus-broker`, `polkitd`, `sshd`, `login`, `agetty`, `getty`, `gdm`, `gdm3`, `gdm-session-worker`, `sddm`, `lightdm`, `xorg`, `xwayland`, `gnome-shell`, `kwin_wayland`, `kwin_x11`, `plasmashell`, `pipewire`, `wireplumber`, `pulseaudio`, `networkmanager`, `wpa_supplicant`, `cron`, `rsyslogd`, `snapd`
    - **macOS Core**: `launchd`, `kernel_task`, `WindowServer`, `loginwindow`, `syslogd`, `configd`, `coreaudiod`, `coreservicesd`, `distnoted`, `fseventsd`, `mds`, `mds_stores`, `notifyd`, `opendirectoryd`, `powerd`, `securityd`, `trustd`, `UserEventAgent`, `cfprefsd`, `Dock`, `Finder`, `SystemUIServer`, `ControlCenter`, `bluetoothd`, `airportd`, `mDNSResponder`
  - Matching is case-insensitive after stripping directory components and optional `.exe` suffix.
- **Responses**:
  - `200 OK`: `{ "ok": true, "pid": 14520, "message": "已终止进程。" }`
  - `403 Forbidden`: `{ "ok": false, "pid": 4, "errorCode": "PROTECTED_PROCESS", "error": "PROTECTED_PROCESS", "message": "..." }`
  - `404 Not Found` (`PROCESS_NOT_FOUND`), `403 ACCESS_DENIED` (if user-context bridge lacks permission).

---

## 8. Mini Terminal over TCP 47999 WebSocket (`GET /agent/v1/terminal/ws`)

### 8.1 Handshake & Authentication
- **Endpoint**: `GET /agent/v1/terminal/ws` (HTTP/1.1 RFC 6455 WebSocket upgrade over existing `TCP 47999` — works transparently over mobile EasyTier `no_tun` without extra port forwards).
- **Toggle Gate**: MUST reject with `403 Forbidden` (`errorCode: "FEATURE_DISABLED"`) BEFORE upgrading whenever `liteConsoleTerminalEnabled == false` (the default).
- **HMAC Auth**:
  - Accepts standard headers (`X-RD-Timestamp`, `X-RD-Nonce`, `X-RD-Signature`) **OR** query parameters (`ts`, `nonce`, `sig`) for mobile WebSocket stacks.
  - Signed canonical string: `GET\n/agent/v1/terminal/ws\n{ts}\n{nonce}\ne3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855`.
- **Console PIN Gate**:
  - When `securityPinRequired == true`, accepts `X-RemoteDesk-Console-Token` + `X-RemoteDesk-Device-Key` headers **OR** `consoleToken` + `deviceKey` query parameters. Rejects with `401` JSON before upgrade if invalid.
- **Terminal Geometry Query Params**:
  - `cols`: optional int, default `120`, clamped `[20, 400]`.
  - `rows`: optional int, default `32`, clamped `[8, 120]`.
- **WebSocket Upgrade**:
  - Client sends `Upgrade: websocket`, `Connection: Upgrade`, `Sec-WebSocket-Key: <base64>`, `Sec-WebSocket-Version: 13`.
  - Server responds `HTTP/1.1 101 Switching Protocols` with `Sec-WebSocket-Accept: Base64(SHA1(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"))`.
  - Standard RFC 6455 framing: client frames MUST be masked; server frames MUST be unmasked; Ping (`0x9`) MUST be answered with Pong (`0xA`); Close (`0x8`) cleanly terminates PTY child process.

### 8.2 JSON Text Frame Protocol

#### Client -> Host
| `type` | Schema | Semantics |
| --- | --- | --- |
| `input` | `{"type":"input","data":"ls -la\r"}` | UTF-8 keystrokes / pasted text written to PTY stdin |
| `resize` | `{"type":"resize","cols":120,"rows":32}` | Resizes ConPTY / `TIOCSWINSZ` (clamped `cols [20,400]`, `rows [8,120]`) |
| `signal` | `{"type":"signal","signal":"SIGINT"}` | Sends control signal (`SIGINT` / `\x03`, `SIGTERM`, `EOF` / `\x04`) |
| `close` | `{"type":"close"}` | Requests graceful PTY termination and WebSocket close |

#### Host -> Client
| `type` | Schema | Semantics |
| --- | --- | --- |
| `ready` | `{"type":"ready","shell":"pwsh.exe","cols":120,"rows":32}` | Sent immediately after PTY spawns |
| `output` | `{"type":"output","data":"..."}` | UTF-8 PTY stdout/stderr stream chunk |
| `exit` | `{"type":"exit","exitCode":0}` | Sent when shell process exits, followed by WS Close |
| `error` | `{"type":"error","code":"TERMINAL_ERROR","message":"..."}` | Runtime terminal error |

---

## 9. Standardized Session Bridge IPC Command Names (Windows & Linux)

Defined in `AgentIpcConstants` (`src/RemoteDesk/Core/AgentProtocol.cs`) so Windows `InteractiveSessionBridge` and Linux `LinuxSessionBridgeServer` use identical IPC verbs:

| Constant | Verb String | Purpose |
| --- | --- | --- |
| `CommandMetricsGet` | `"metrics_get"` | Sample live `HardwareMetricsSnapshot` |
| `CommandThumbnailCapture` | `"thumbnail_capture"` | Privacy-gated JPEG thumbnail capture |
| `CommandFilesList` | `"files_list"` | User-context directory listing |
| `CommandFilesCommitUpload` | `"files_commit_upload"` | User-context atomic placement of staged upload |
| `CommandFilesStat` | `"files_stat"` | User-context file size/existence check for download |
| `CommandFilesReadRange` | `"files_read_range"` | User-context byte-range read for download streaming |
| `CommandProcessesList` | `"processes_list"` | Enumerate running processes |
| `CommandProcessesKill` | `"processes_kill"` | User-context process termination |
| `CommandTerminalOpen` | `"terminal_open"` | Spawn user-context ConPTY / PTY session |
| `CommandTerminalInput` | `"terminal_input"` | Write stdin to terminal session |
| `CommandTerminalResize` | `"terminal_resize"` | Resize PTY window |
| `CommandTerminalSignal` | `"terminal_signal"` | Deliver signal (e.g. `SIGINT`) |
| `CommandTerminalClose` | `"terminal_close"` | Terminate and clean up terminal session |

---

## 10. Canonical Error Codes Summary

| HTTP Status | `errorCode` | Trigger |
| --- | --- | --- |
| `400` | `BAD_REQUEST` / `INVALID_REQUEST` / `INVALID_PATH` / `INVALID_CHUNK` / `CHUNK_CHECKSUM_MISMATCH` / `CHECKSUM_MISMATCH` | Malformed request, path traversal, or digest mismatch |
| `401` | `INVALID_SIGNATURE` / `AGENT_UNCONFIGURED` | HMAC auth failure or missing `agentAuthKey` |
| `401` | `CONSOLE_PIN_REQUIRED` / `CONSOLE_TOKEN_INVALID` / `INVALID_SECURITY_PIN` | Console Security PIN gate failure |
| `403` | `FEATURE_DISABLED` | Host toggle disabled (including default-off `liteConsoleTerminalEnabled`) |
| `403` | `PROTECTED_PROCESS` | Attempt to kill a protected system or RemoteDesk/engine process |
| `403` | `ACCESS_DENIED` | Interactive user lacks filesystem/process permission |
| `404` | `NOT_FOUND` / `PATH_NOT_FOUND` / `FILE_NOT_FOUND` / `UPLOAD_NOT_FOUND` / `PROCESS_NOT_FOUND` | Missing resource or legacy host |
| `409` | `UPLOAD_INCOMPLETE` | Commit attempted before all chunks are uploaded |
| `413` | `PAYLOAD_TOO_LARGE` | Request or chunk exceeds size limit |
| `416` | `RANGE_NOT_SATISFIABLE` | Invalid HTTP `Range` on `/agent/v1/files/download` |
| `423` | `THUMBNAIL_BLOCKED` | Thumbnail blocked (`privacy_active`, `desktop_locked`, `no_user_session`, `disabled`) |
| `501` | `NOT_IMPLEMENTED` | Host backend does not implement this Lite Console capability |
| `503` | `TOO_MANY_SESSIONS` | Concurrent WebSocket terminal session limit reached |

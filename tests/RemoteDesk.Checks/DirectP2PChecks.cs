using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RemoteDesk;

internal static class DirectP2PChecks
{
    public static IReadOnlyList<(string Name, Action Run)> CreateTests(string tempRoot) =>
    [
        ("DirectP2PKeyDeriver matches RFC 5869 HKDF-SHA256 fixed cross-platform test vectors", () =>
        {
            // Fixed cross-platform vectors (Phase 2 Swift / Kotlin must match these exact outputs).
            const string name1 = "rdp2p-9f3a7c1e4b820d6a";
            const string secret1 = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8";
            const string expected1 = "d4a4a0acc95f0882b2ae3c5355005107fdabd143e8cac241767cf27bf671ff3e";

            const string name2 = "rdp2p-0123456789abcdef";
            const string secret2 = "AbCdEfGh12345678IjKlMnOpQrStUvWx";
            const string expected2 = "34cc70d97c59ccfb984066fa09fc305045387a0a90e96d5b22bb8746c22a4830";

            var actual1 = DirectP2PKeyDeriver.DeriveAgentAuthKey(name1, secret1);
            var actual2 = DirectP2PKeyDeriver.DeriveAgentAuthKey(name2, secret2);

            Equal(expected1, actual1);
            Equal(expected2, actual2);
            Equal(64, actual1.Length);
            Equal(true, actual1.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')));

            // Cross-verify against an independent manual RFC 5869 Extract + Expand using HMAC-SHA256.
            Equal(ReferenceHkdfSha256Hex(name1, secret1), actual1);
            Equal(ReferenceHkdfSha256Hex(name2, secret2), actual2);

            // Determinism & domain separation: slight changes must yield distinct keys.
            Equal(actual1, DirectP2PKeyDeriver.DeriveAgentAuthKey(name1, secret1));
            Equal(false, string.Equals(actual1, DirectP2PKeyDeriver.DeriveAgentAuthKey(name1 + "x", secret1), StringComparison.Ordinal));
            Equal(false, string.Equals(actual1, DirectP2PKeyDeriver.DeriveAgentAuthKey(name1, secret1 + "x"), StringComparison.Ordinal));

            // Null / empty / whitespace inputs are rejected.
            Throws<ArgumentException>(() => DirectP2PKeyDeriver.DeriveAgentAuthKey("", secret1));
            Throws<ArgumentException>(() => DirectP2PKeyDeriver.DeriveAgentAuthKey("   ", secret1));
            Throws<ArgumentException>(() => DirectP2PKeyDeriver.DeriveAgentAuthKey(name1, ""));
            Throws<ArgumentException>(() => DirectP2PKeyDeriver.DeriveAgentAuthKey(name1, "   "));
        }),

        ("DirectP2PInviteUri generates, formats, parses, masks, and enforces strong entropy & anti-injection rules", () =>
        {
            var generated1 = DirectP2PInviteUri.Generate(
                label: "  家与公司直连组网  ",
                peerUrls:
                [
                    "tcp://public.easytier.cn:11010",
                    "TCP://PUBLIC.EASYTIER.CN:11010", // duplicate case-insensitive
                    "wss://public.easytier.cn:11012",
                ]);
            var generated2 = DirectP2PInviteUri.Generate();

            Equal(DirectP2PInviteUri.CurrentVersion, generated1.Version);
            Equal(true, generated1.NetworkName.StartsWith("rdp2p-", StringComparison.Ordinal));
            Equal(22, generated1.NetworkName.Length); // "rdp2p-" + 16 hex
            Equal(DirectP2PInviteUri.GeneratedSecretLength, generated1.NetworkSecret.Length);
            Equal("家与公司直连组网", generated1.Label);
            Equal(2, generated1.PeerUrls.Count);
            Equal("tcp://public.easytier.cn:11010", generated1.PeerUrls[0]);
            Equal("wss://public.easytier.cn:11012", generated1.PeerUrls[1]);
            Equal(false, string.Equals(generated1.NetworkName, generated2.NetworkName, StringComparison.Ordinal));
            Equal(false, string.Equals(generated1.NetworkSecret, generated2.NetworkSecret, StringComparison.Ordinal));

            var uri = DirectP2PInviteUri.Format(generated1);
            Equal(true, uri.StartsWith(DirectP2PInviteUri.UriPrefix, StringComparison.Ordinal));
            var encodedBody = uri[DirectP2PInviteUri.UriPrefix.Length..];
            Equal(false, encodedBody.Contains('+'));
            Equal(false, encodedBody.Contains('/'));
            Equal(false, encodedBody.Contains('='));

            // Round-trip parse with optional peerUrls and label.
            var parsed = DirectP2PInviteUri.Parse(uri);
            Equal(generated1.Version, parsed.Version);
            Equal(generated1.NetworkName, parsed.NetworkName);
            Equal(generated1.NetworkSecret, parsed.NetworkSecret);
            Equal(generated1.Label, parsed.Label);
            Equal(true, generated1.PeerUrls.SequenceEqual(parsed.PeerUrls));

            // Round-trip with no peerUrls and no label.
            var minimalUri = DirectP2PInviteUri.Format(generated2);
            var minimalParsed = DirectP2PInviteUri.Parse(minimalUri);
            Equal(generated2.NetworkName, minimalParsed.NetworkName);
            Equal(generated2.NetworkSecret, minimalParsed.NetworkSecret);
            Equal(0, minimalParsed.PeerUrls.Count);
            Equal<string?>(null, minimalParsed.Label);

            // Format from DirectP2PConfig with includeCustomPeers true vs false.
            var cfg = DirectP2PConfig.CreateProtected(
                networkName: "my-office-mesh-99",
                plaintextNetworkSecret: "MyStr0ngCustomP2PSecret2026",
                label: "办公室节点",
                peerUrls: ["tcp://relay.example.com:11010"]);
            var withPeers = DirectP2PInviteUri.Parse(DirectP2PInviteUri.Format(cfg, "MyStr0ngCustomP2PSecret2026", includeCustomPeers: true));
            Equal(1, withPeers.PeerUrls.Count);
            Equal("tcp://relay.example.com:11010", withPeers.PeerUrls[0]);
            var withoutPeers = DirectP2PInviteUri.Parse(DirectP2PInviteUri.Format(cfg, "MyStr0ngCustomP2PSecret2026", includeCustomPeers: false));
            Equal(0, withoutPeers.PeerUrls.Count);
            Equal("办公室节点", withoutPeers.Label);

            // MaskForDisplay hides full payload while preserving prefix.
            var masked = DirectP2PInviteUri.MaskForDisplay(uri);
            Equal(true, masked.StartsWith(DirectP2PInviteUri.UriPrefix, StringComparison.Ordinal));
            Equal(true, masked.Contains("••••••••", StringComparison.Ordinal));
            Equal(false, masked.Contains(generated1.NetworkSecret, StringComparison.Ordinal));
            Equal("", DirectP2PInviteUri.MaskForDisplay("  "));

            // Valid high-entropy custom credentials pass validation (note: '!' is forbidden by EasyTierConfig.ValidateNetworkToken).
            Equal(true, DirectP2PInviteUri.TryValidateStrength("office-mesh-2026x", "Str0ngSecret_98765", out var okErr));
            Equal<string?>(null, okErr);
            Equal(false, DirectP2PInviteUri.TryValidateStrength("office-mesh-2026x", "Str0ngSecret!98765", out var bangErr));
            Equal(true, !string.IsNullOrWhiteSpace(bangErr));

            // Weak network names must be rejected.
            string[] weakNames =
            [
                "short9999",         // < 10 chars
                "remotedesk",        // blacklisted weak name
                "remotedesk-p2p",    // blacklisted weak name
                "rdp2p-test",        // blacklisted suffix after rdp2p-
                "1234567890",        // blacklisted sequence
                "aaaaaaaaaa",        // < 4 distinct chars
                "rdp2p-1111111111",  // < 4 distinct chars in body
                "-leading-dash-name",// CLI option injection
                "bad;name;inject12", // shell metacharacter
            ];
            foreach (var weakName in weakNames)
            {
                Equal(false, DirectP2PInviteUri.TryValidateStrength(weakName, "ValidStr0ngSecret2026", out var err));
                Equal(true, !string.IsNullOrWhiteSpace(err));
            }

            // Weak network secrets must be rejected.
            string[] weakSecrets =
            [
                "Short1A2b3C4d5E",          // 15 chars (< 16)
                "onlylowercaseletters",     // only 1 character class
                "ONLYUPPERCASELETTERS",     // only 1 character class
                "12345678901234567890",     // only 1 character class
                "aA1aA1aA1aA1aA1aA1",       // only 3 distinct chars (< 4)
                "-LeadingDashSecret123",    // CLI option injection
                "Secret With Spaces 123",   // whitespace injection
                "Secret&CalcInjection123",  // shell metacharacter
            ];
            foreach (var weakSecret in weakSecrets)
            {
                Equal(false, DirectP2PInviteUri.TryValidateStrength("rdp2p-9f3a7c1e4b820d6a", weakSecret, out var err));
                Equal(true, !string.IsNullOrWhiteSpace(err));
            }

            // Malformed URIs must be rejected cleanly by TryParse and throw in Parse.
            string?[] badUris =
            [
                null,
                "",
                "   ",
                "http://p2p/v1/abc",
                "remotedesk://p2p/v1/",
                "remotedesk://p2p/v1/not+valid/base64=",
                "remotedesk://p2p/v1/a", // invalid base64url length (mod 4 == 1)
                "remotedesk://p2p/v1/" + Base64UrlEncodeUtf8("not-json"),
                "remotedesk://p2p/v1/" + Base64UrlEncodeUtf8("""{"v":2,"n":"rdp2p-9f3a7c1e4b820d6a","s":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8"}"""),
                "remotedesk://p2p/v1/" + Base64UrlEncodeUtf8("""{"v":1,"n":"test","s":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8"}"""),
                "remotedesk://p2p/v1/" + Base64UrlEncodeUtf8("""{"v":1,"n":"rdp2p-9f3a7c1e4b820d6a","s":"weak"}"""),
                "remotedesk://p2p/v1/" + Base64UrlEncodeUtf8("""{"v":1,"n":"rdp2p-9f3a7c1e4b820d6a","s":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8","p":["http://evil.com:80"]}"""),
                "remotedesk://p2p/v1/" + Base64UrlEncodeUtf8("""{"v":1,"n":"rdp2p-9f3a7c1e4b820d6a","s":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8","l":"123456789012345678901234567890123"}"""),
                uri + " extra-space",
                "remotedesk://p2p/v1/" + new string('A', 4100),
            ];
            foreach (var bad in badUris)
            {
                Equal(false, DirectP2PInviteUri.TryParse(bad, out var failedPayload, out var failedErr));
                Equal<DirectP2PInvitePayload?>(null, failedPayload);
                Equal(true, !string.IsNullOrWhiteSpace(failedErr));
                Throws<ArgumentException>(() => DirectP2PInviteUri.Parse(bad ?? ""));
            }
        }),

        ("EasyTierConfig supports multi-PeerUrls deduplication, cap at 6, legacy compatibility, and injection rejection", () =>
        {
            // Legacy PeerUrl + FallbackPeerUrl without PeerUrls remains 100% compatible.
            var legacy = EasyTierConfig.Validate(new EasyTierConfig
            {
                Enabled = true,
                NetworkName = "rdp2p-9f3a7c1e4b820d6a",
                NetworkSecret = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
                PeerUrl = "tcp://primary.example.com:11010",
                FallbackPeerUrl = "udp://fallback.example.com:11010",
            });
            Equal("tcp://primary.example.com:11010|udp://fallback.example.com:11010", string.Join('|', legacy.GetEffectivePeerUrls()));
            Equal<IReadOnlyList<string>?>(null, legacy.PeerUrls);

            // Multi-PeerUrls merges PeerUrl -> FallbackPeerUrl -> PeerUrls, dedupes case-insensitively, caps at 6.
            var multi = EasyTierConfig.Validate(new EasyTierConfig
            {
                Enabled = true,
                NetworkName = "rdp2p-9f3a7c1e4b820d6a",
                NetworkSecret = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
                PeerUrl = "tcp://node1.example.com:11010",
                FallbackPeerUrl = "udp://node2.example.com:11010",
                PeerUrls =
                [
                    "TCP://NODE1.EXAMPLE.COM:11010", // duplicate of PeerUrl
                    "tcp://node3.example.com:11010",
                    "wss://node4.example.com:11012",
                    "tcp://node5.example.com:11010",
                    "udp://node6.example.com:11010",
                    "tcp://node7.example.com:11010", // exceeds cap of 6
                    "tcp://node8.example.com:11010", // exceeds cap of 6
                ],
            });
            var effective = multi.GetEffectivePeerUrls();
            Equal(EasyTierConfig.MaxEffectivePeerUrls, effective.Count);
            Equal(
                "tcp://node1.example.com:11010|udp://node2.example.com:11010|tcp://node3.example.com:11010|wss://node4.example.com:11012|tcp://node5.example.com:11010|udp://node6.example.com:11010",
                string.Join('|', effective));

            // Injection / invalid scheme in PeerUrls must be rejected by Validate().
            string[] badExtraPeers =
            [
                "http://bad.example.com:11010",
                "tcp://bad.example.com:11010&calc",
                "tcp://bad.example.com:11010 --evil",
                "--peer=tcp://1.2.3.4:11010",
                "tcp://bad.example.com:11010\nid",
            ];
            foreach (var badPeer in badExtraPeers)
            {
                Throws<ArgumentException>(() => EasyTierConfig.Validate(new EasyTierConfig
                {
                    NetworkName = "rdp2p-9f3a7c1e4b820d6a",
                    NetworkSecret = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
                    PeerUrls = ["tcp://good.example.com:11010", badPeer],
                }));
            }

            // DirectP2PConfig.ToEasyTierConfig wires AutoAssignIpv4 (-d) and passes multiple -p args to easytier-core.
            var root = Path.Combine(tempRoot, "p2p-et-args-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var fakeCore = Path.Combine(root, "easytier-core.exe");
            File.WriteAllBytes(fakeCore, []);

            var p2p = DirectP2PConfig.CreateProtected(
                networkName: "rdp2p-9f3a7c1e4b820d6a",
                plaintextNetworkSecret: "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
                peerUrls: ["tcp://custom.relay.example:11010"],
                useBuiltinPublicPeers: true);
            var etConfig = p2p.ToEasyTierConfig("K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8");
            Equal(true, etConfig.AutoAssignIpv4);
            Equal(true, etConfig.GetEffectivePeerUrls().Count >= 4); // custom + 3 built-ins
            Equal("tcp://custom.relay.example:11010", etConfig.GetEffectivePeerUrls()[0]);

            var startInfo = EasyTierManager.CreateCoreStartInfo(fakeCore, etConfig);
            Equal(true, startInfo.ArgumentList.Contains("-d"));
            var pFlagCount = startInfo.ArgumentList.Count(a => a == "-p");
            Equal(etConfig.GetEffectivePeerUrls().Count, pFlagCount);
        }),

        ("PublicRelayCatalog provides valid built-ins, parses/filters remote JSON, and falls back gracefully on errors", () =>
        {
            Equal(true, PublicRelayCatalog.BuiltinPeers.Count >= 3);
            foreach (var peer in PublicRelayCatalog.BuiltinPeers)
            {
                Equal(peer.Url, EasyTierConfig.ValidatePeerUrl(peer.Url));
                Equal(true, !string.IsNullOrWhiteSpace(peer.Label));
            }

            // Parse valid + invalid mixed remote JSON: invalid URLs and duplicates are filtered out.
            var mixedJson = """
            {
              "version": 1,
              "updatedAt": "2026-04-12",
              "peers": [
                { "url": "tcp://relay-a.example.com:11010", "label": "Node A\nInjected", "region": "CN", "enabledByDefault": true },
                { "url": "TCP://RELAY-A.EXAMPLE.COM:11010", "label": "Duplicate A", "region": "CN" },
                { "url": "http://evil.example.com:80", "label": "Bad Scheme" },
                { "url": "tcp://evil.example.com:11010&calc", "label": "Shell Injection" },
                { "url": "wss://relay-b.example.com:11012/et", "label": "Node B", "region": "HK", "enabledByDefault": false },
                { "url": "", "label": "Empty" }
              ]
            }
            """;
            var parsed = PublicRelayCatalog.ParseRemoteCatalogJson(mixedJson);
            Equal(2, parsed.Count);
            Equal("tcp://relay-a.example.com:11010", parsed[0].Url);
            Equal(false, parsed[0].Label.Contains('\n'));
            Equal("CN", parsed[0].Region);
            Equal(true, parsed[0].EnabledByDefault);
            Equal("wss://relay-b.example.com:11012/et", parsed[1].Url);
            Equal("HK", parsed[1].Region);
            Equal(false, parsed[1].EnabledByDefault);

            // Reject unsupported version and malformed JSON.
            Equal(0, PublicRelayCatalog.ParseRemoteCatalogJson("""{"version":99,"peers":[{"url":"tcp://a.example.com:11010"}]}""").Count);
            Equal(0, PublicRelayCatalog.ParseRemoteCatalogJson("{broken json").Count);
            Equal(0, PublicRelayCatalog.ParseRemoteCatalogJson("").Count);

            // BuildRemoteCatalogUrls includes mirror prefix when valid HTTPS, skips invalid mirror.
            var mirroredCandidates = PublicRelayCatalog.BuildRemoteCatalogUrls("owner/repo", "https://mirror.example.com/");
            Equal(true, mirroredCandidates.Count >= 2);
            Equal(true, mirroredCandidates[0].StartsWith("https://mirror.example.com/https://", StringComparison.OrdinalIgnoreCase));
            Equal("https://raw.githubusercontent.com/owner/repo/main/docs/public-peers.json", mirroredCandidates[^1]);

            var noMirrorCandidates = PublicRelayCatalog.BuildRemoteCatalogUrls("owner/repo", "http://insecure.example.com/");
            Equal(1, noMirrorCandidates.Count);
            Equal("https://raw.githubusercontent.com/owner/repo/main/docs/public-peers.json", noMirrorCandidates[0]);

            // FetchRemotePeersAsync: mirror fails -> falls back to direct raw URL and succeeds.
            var validRemoteJson = """
            {
              "version": 1,
              "peers": [
                { "url": "tcp://fresh.easytier.example:11010", "label": "Fresh TCP", "region": "SG", "enabledByDefault": true }
              ]
            }
            """;
            using (var client = new HttpClient(new StubHttpHandler(req =>
            {
                if (req.RequestUri!.Host.Equals("mirror.example.com", StringComparison.OrdinalIgnoreCase))
                    return new HttpResponseMessage(HttpStatusCode.BadGateway);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(validRemoteJson, Encoding.UTF8, "application/json"),
                };
            })))
            {
                var res = PublicRelayCatalog.FetchRemotePeersAsync("owner/repo", "https://mirror.example.com/", client).GetAwaiter().GetResult();
                Equal(true, res.Succeeded);
                Equal(false, res.UsedFallback);
                Equal(1, res.Peers.Count);
                Equal("tcp://fresh.easytier.example:11010", res.Peers[0].Url);
                Equal(true, res.SourceUrl?.Contains("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) == true);
            }

            // FetchRemotePeersAsync: all endpoints fail or return only invalid URLs -> graceful fallback to BuiltinPeers.
            using (var failingClient = new HttpClient(new StubHttpHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"version":1,"peers":[{"url":"http://not-allowed:80"}]}""", Encoding.UTF8, "application/json"),
                })))
            {
                var fallback = PublicRelayCatalog.FetchRemotePeersAsync("owner/repo", null, failingClient).GetAwaiter().GetResult();
                Equal(false, fallback.Succeeded);
                Equal(true, fallback.UsedFallback);
                Equal(PublicRelayCatalog.BuiltinPeers.Count, fallback.Peers.Count);
                Equal(true, !string.IsNullOrWhiteSpace(fallback.ErrorMessage));
            }

            // MergeEffectivePeerUrls priority: custom > cached remote (enabledByDefault) > built-in; cap at 6.
            var cache = new PublicRelayCache(
                Peers:
                [
                    new PublicRelayPeerEntry("tcp://cached1.example.com:11010", "Cached 1", "CN", true),
                    new PublicRelayPeerEntry("tcp://disabled.example.com:11010", "Disabled", "CN", false),
                ],
                FetchedAtUtc: 1_760_000_000);
            var cfgWithBuiltin = DirectP2PConfig.CreateProtected(
                "rdp2p-9f3a7c1e4b820d6a",
                "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
                peerUrls: ["tcp://my-private.example.com:11010"],
                useBuiltinPublicPeers: true);
            var merged = PublicRelayCatalog.MergeEffectivePeerUrls(cfgWithBuiltin, cache);
            Equal("tcp://my-private.example.com:11010", merged[0]);
            Equal("tcp://cached1.example.com:11010", merged[1]);
            Equal(false, merged.Contains("tcp://disabled.example.com:11010"));
            Equal(true, merged.Contains(PublicRelayCatalog.BuiltinPeerUrls[0]));
            Equal(true, PublicRelayCatalog.UsesPublicRelayPeers(cfgWithBuiltin, cache));

            // Private-only config with UseBuiltinPublicPeers=false does NOT use public relay peers.
            var privateOnly = cfgWithBuiltin with { UseBuiltinPublicPeers = false };
            var mergedPrivate = PublicRelayCatalog.MergeEffectivePeerUrls(privateOnly, cache);
            Equal(1, mergedPrivate.Count);
            Equal("tcp://my-private.example.com:11010", mergedPrivate[0]);
            Equal(false, PublicRelayCatalog.UsesPublicRelayPeers(privateOnly, cache));

            // If user manually puts a known public URL in PeerUrls even with UseBuiltinPublicPeers=false, UsesPublicRelayPeers detects it.
            var manualPublic = privateOnly with { PeerUrls = [PublicRelayCatalog.BuiltinPeerUrls[0]] };
            Equal(true, PublicRelayCatalog.UsesPublicRelayPeers(manualPublic, cache));
        }),

        ("DirectP2PPeerDiscovery binds by DeviceKey, rebinds IP on reboot, preserves/removes offline cache, flags public relay, and filters non-RemoteDesk peers", () =>
        {
            const long t1 = 1_760_000_100;
            const long t2 = 1_760_000_500;
            const string authKey = "d4a4a0acc95f0882b2ae3c5355005107fdabd143e8cac241767cf27bf671ff3e";

            // Existing cached devices before discovery:
            // - dev-home had old IP 10.126.126.10 (will reboot to 10.126.126.42)
            // - dev-offline is currently offline (must be preserved in main device list)
            IReadOnlyList<DirectP2PCachedDevice> initialCache =
            [
                new DirectP2PCachedDevice
                {
                    DeviceKey = "dev-home",
                    DeviceName = "Home-Desktop",
                    LastVirtualIpv4 = "10.126.126.10",
                    LastSeenUtc = t1,
                    SunshinePort = 47989,
                    AgentPort = 47999,
                    SecurityPinRequired = true,
                    SupportsLiteConsole = true,
                    AgentVersion = "2.4.0",
                    HardwareSummary = "RTX 4080 · 32GB",
                },
                new DirectP2PCachedDevice
                {
                    DeviceKey = "dev-offline",
                    DeviceName = "Lab-Workstation",
                    LastVirtualIpv4 = "10.126.126.20",
                    LastSeenUtc = t1 - 300,
                    SunshinePort = 47989,
                    AgentPort = 47999,
                    SecurityPinRequired = false,
                    SupportsLiteConsole = true,
                    AgentVersion = "2.4.0",
                    HardwareSummary = "RTX 4060 · 16GB",
                },
            ];

            var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dev-home"] = "家里主力机",
                ["dev-offline"] = "实验室主机",
            };

            IReadOnlyList<EasyTierPeerInfo> peers =
            [
                // Self peer -> must be filtered out
                new EasyTierPeerInfo("MY-LAPTOP", "10.126.126.1/24", EasyTierManager.ConnectionTypeSelf, 0, "local", true),
                // Pure public relay server without virtual IP -> must be filtered out
                new EasyTierPeerInfo("PublicServer_cn", "", EasyTierManager.ConnectionTypeRelay, 25, "tcp", false),
                // Home desktop rebooted with a NEW virtual IP (10.126.126.42/24), P2P direct
                new EasyTierPeerInfo("HOME-PC", "10.126.126.42/24", EasyTierManager.ConnectionTypeP2P, 14.5, "udp", false),
                // Office PC connected via Relay (should be flagged IsPublicRelay=true)
                new EasyTierPeerInfo("OFFICE-PC", "10.126.126.55", EasyTierManager.ConnectionTypeRelay, 68.2, "tcp", false),
                // Non-RemoteDesk EasyTier peer (probe fails -> must NOT appear in device list)
                new EasyTierPeerInfo("NAS-ROUTER", "10.126.126.99", EasyTierManager.ConnectionTypeP2P, 8.0, "udp", false),
            ];

            var candidates = DirectP2PPeerDiscovery.FilterProbeCandidates(peers, localVirtualIpv4: "10.126.126.1", localHostName: "MY-LAPTOP");
            Equal(3, candidates.Count);
            Equal("10.126.126.42", candidates[0].VirtualIpv4); // CIDR suffix stripped

            var probedIps = new List<string>();
            var discovery = DirectP2PPeerDiscovery.DiscoverAsync(
                easyTierPeers: peers,
                agentAuthKey: authKey,
                existingCachedDevices: initialCache,
                probeAsync: (host, port, key, _) =>
                {
                    lock (probedIps) probedIps.Add(host);
                    Equal(47999, port);
                    Equal(authKey, key);

                    if (host == "10.126.126.42")
                    {
                        return Task.FromResult<(bool, AgentPeerInfoDto?, string?)>((
                            true,
                            new AgentPeerInfoDto(
                                DeviceKey: "dev-home",
                                Hostname: "HOME-PC",
                                SunshineReady: true,
                                SunshinePort: 47989,
                                SecurityPinRequired: true,
                                AgentVersion: "2.4.1",
                                SupportsLiteConsole: true,
                                LiteConsoleFilesEnabled: true,
                                LiteConsoleProcessesEnabled: true,
                                LiteConsoleTerminalEnabled: false),
                            null));
                    }

                    if (host == "10.126.126.55")
                    {
                        return Task.FromResult<(bool, AgentPeerInfoDto?, string?)>((
                            true,
                            new AgentPeerInfoDto(
                                DeviceKey: "dev-office",
                                Hostname: "OFFICE-PC",
                                SunshineReady: true,
                                SunshinePort: 47989,
                                SecurityPinRequired: false,
                                AgentVersion: "2.4.1",
                                IsBeingControlled: true,
                                ControlledByName: "iPad",
                                SupportsLiteConsole: true),
                            null));
                    }

                    // 10.126.126.99 is a non-RemoteDesk peer (port 47999 closed/timeout)
                    return Task.FromResult<(bool, AgentPeerInfoDto?, string?)>((false, null, "Connection refused"));
                },
                deviceAliases: aliases,
                localDeviceKey: "dev-self",
                localVirtualIpv4: "10.126.126.1",
                localHostName: "MY-LAPTOP",
                usingPublicRelay: true,
                nowUnixSeconds: t2).GetAwaiter().GetResult();

            Equal(3, discovery.ProbedPeerCount);
            Equal(2, discovery.OnlineDeviceCount);
            Equal(1, discovery.OfflineCachedCount);
            Equal(3, discovery.Devices.Count); // 2 online + 1 offline cached (NAS excluded)

            // Ordering: online P2P first, then online PublicRelay, then offline cached.
            var home = discovery.Devices[0];
            Equal("dev-home", home.DeviceKey);
            Equal("家里主力机", home.DisplayName);      // alias preserved across IP change!
            Equal("10.126.126.42", home.VirtualIpv4);  // auto-rebound from .10 to .42!
            Equal(true, home.IsOnline);
            Equal(false, home.IsPublicRelay);
            Equal("RTX 4080 · 32GB", home.HardwareSummary); // cached hardware summary preserved
            Equal("2.4.1", home.AgentVersion);

            var office = discovery.Devices[1];
            Equal("dev-office", office.DeviceKey);
            Equal("OFFICE-PC", office.DisplayName);
            Equal("10.126.126.55", office.VirtualIpv4);
            Equal(true, office.IsOnline);
            Equal(true, office.IsPublicRelay);         // flagged as public relay!
            Equal(true, office.IsBeingControlled);
            Equal("iPad", office.ControlledByName);
            var syncedOffice = office.ToSyncedDeviceInfo();
            Equal("p2p:dev-office", syncedOffice.Id);
            Equal("controlled", syncedOffice.RemoteControlState);

            var offline = discovery.Devices[2];
            Equal("dev-offline", offline.DeviceKey);
            Equal("实验室主机", offline.DisplayName);   // alias synced even while offline
            Equal("10.126.126.20", offline.VirtualIpv4);
            Equal(false, offline.IsOnline);
            Equal(false, offline.IsPublicRelay);
            Equal(true, offline.SupportsLiteConsole);
            Equal("RTX 4060 · 16GB", offline.HardwareSummary);

            // UpdatedCache persisted new IP for dev-home and kept dev-offline.
            Equal(3, discovery.UpdatedCache.Count);
            var cachedHome = discovery.UpdatedCache.Single(d => d.DeviceKey == "dev-home");
            Equal("10.126.126.42", cachedHome.LastVirtualIpv4);
            Equal(t2, cachedHome.LastSeenUtc);

            // Private relay mode (usingPublicRelay: false) must NOT set IsPublicRelay even when ConnectionType is Relay.
            var privateRelayMerge = DirectP2PPeerDiscovery.MergeDiscoveryResults(
                onlineProbes:
                [
                    new DirectP2PProbeOutcome(
                        new EasyTierPeerInfo("OFFICE-PC", "10.126.126.55", EasyTierManager.ConnectionTypeRelay, 22, "tcp", false),
                        new AgentPeerInfoDto("dev-office", "OFFICE-PC", true, 47989, false)),
                ],
                existingCachedDevices: null,
                usingPublicRelay: false,
                nowUnixSeconds: t2);
            Equal(false, privateRelayMerge.Devices.Single().IsPublicRelay);

            // RemoveCachedDevice removes only the targeted DeviceKey (case-insensitive).
            var afterRemove = DirectP2PPeerDiscovery.RemoveCachedDevice(discovery.UpdatedCache, "DEV-OFFLINE");
            Equal(2, afterRemove.Count);
            Equal(false, afterRemove.Any(d => d.DeviceKey == "dev-offline"));
            Equal(true, afterRemove.Any(d => d.DeviceKey == "dev-home"));
        }),

        ("SettingsStore persists NetworkMode, protected DirectP2P config, DirectP2PCachedDevices, PublicRelayCache, and migrates legacy settings cleanly", () =>
        {
            var path = Path.Combine(tempRoot, "p2p-settings", "settings.json");
            var store = new SettingsStore(path);

            // 1. Legacy settings with Account session token (no networkMode field) -> effective CloudSync.
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, """
            {
              "devices": [
                { "name": "局域网台式机", "hostAddress": "192.168.1.88" }
              ],
              "account": {
                "serverUrl": "https://sync.example.com",
                "username": "alice",
                "protectedSessionToken": "plain:tok-legacy"
              }
            }
            """);
            var legacyCloud = store.Load();
            Equal<NetworkMode?>(null, legacyCloud.NetworkMode);
            Equal(NetworkMode.CloudSync, legacyCloud.GetEffectiveNetworkMode());
            Equal(1, legacyCloud.Devices.Count);

            // 2. Legacy settings without Account or DirectP2P -> effective Manual.
            File.WriteAllText(path, """{"useDarkTheme":true}""");
            var legacyManual = store.Load();
            Equal<NetworkMode?>(null, legacyManual.NetworkMode);
            Equal(NetworkMode.Manual, legacyManual.GetEffectiveNetworkMode());

            // 3. Save DirectP2P alongside existing Account and manual LAN devices: secret must be encrypted on disk.
            const string rawSecret = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8";
            var saved = legacyCloud with
            {
                NetworkMode = NetworkMode.DirectP2P,
                DirectP2P = new DirectP2PConfig
                {
                    Enabled = true,
                    Label = "我的无服务器组网",
                    NetworkName = "rdp2p-9f3a7c1e4b820d6a",
                    ProtectedNetworkSecret = rawSecret, // raw plaintext should be auto-protected on Save()
                    PeerUrls = ["tcp://custom.relay.example:11010"],
                    UseBuiltinPublicPeers = true,
                    RouteMode = EasyTierRouteMode.AutoDirect,
                    AutoStartWithApp = true,
                },
                DirectP2PCachedDevices =
                [
                    new DirectP2PCachedDevice
                    {
                        DeviceKey = "dev-home",
                        DeviceName = "家里电脑",
                        LastVirtualIpv4 = "10.126.126.42",
                        LastSeenUtc = 1_760_000_500,
                        SunshinePort = 47989,
                        AgentPort = 47999,
                        SecurityPinRequired = true,
                        SupportsLiteConsole = true,
                        AgentVersion = "2.4.1",
                        HardwareSummary = "RTX 4080",
                    },
                ],
                PublicRelayCache = new PublicRelayCache(
                    Peers: [new PublicRelayPeerEntry("tcp://public.easytier.cn:11010", "官方节点", "CN", true)],
                    FetchedAtUtc: 1_760_000_400,
                    SourceUrl: "https://raw.githubusercontent.com/owner/repo/main/docs/public-peers.json"),
            };
            store.Save(saved);

            var diskJson = File.ReadAllText(path);
            Equal(true, diskJson.Contains("\"direct_p2p\"", StringComparison.Ordinal));
            // On Windows (DPAPI) and Linux (AES-GCM), plaintext secret must NEVER appear verbatim on disk.
            Equal(false, diskJson.Contains($"\"{rawSecret}\"", StringComparison.Ordinal));

            var loaded = new SettingsStore(path).Load();
            Equal(NetworkMode.DirectP2P, loaded.NetworkMode);
            Equal(NetworkMode.DirectP2P, loaded.GetEffectiveNetworkMode());
            Equal(1, loaded.Devices.Count);                     // manual LAN devices preserved
            Equal("alice", loaded.Account?.Username);           // CloudSync account preserved
            Equal("rdp2p-9f3a7c1e4b820d6a", loaded.DirectP2P?.NetworkName);
            Equal("我的无服务器组网", loaded.DirectP2P?.Label);
            Equal(rawSecret, loaded.DirectP2P?.TryUnprotectNetworkSecret());
            Equal("tcp://custom.relay.example:11010", loaded.DirectP2P?.PeerUrls?.Single());
            Equal(1, loaded.DirectP2PCachedDevices?.Count);
            Equal("dev-home", loaded.DirectP2PCachedDevices![0].DeviceKey);
            Equal("10.126.126.42", loaded.DirectP2PCachedDevices[0].LastVirtualIpv4);
            Equal(1, loaded.PublicRelayCache?.Peers.Count);

            // 4. Switching back to CloudSync preserves DirectP2P config intact.
            store.Save(loaded with { NetworkMode = NetworkMode.CloudSync });
            var switchedBack = new SettingsStore(path).Load();
            Equal(NetworkMode.CloudSync, switchedBack.GetEffectiveNetworkMode());
            Equal("rdp2p-9f3a7c1e4b820d6a", switchedBack.DirectP2P?.NetworkName);
            Equal(rawSecret, switchedBack.DirectP2P?.TryUnprotectNetworkSecret());
            Equal("alice", switchedBack.Account?.Username);
        }),

        ("DirectP2PInviteUri supports backward-compatible TargetHost (h), masked invite detection, and clean labels", () =>
        {
            Equal("P2P 直连组网", NetworkMode.DirectP2P.GetDisplayLabel());
            Equal("账号同步", NetworkMode.CloudSync.GetDisplayLabel());

            // 1. Full TargetHost round-trip & exact wire JSON schema ("h": {"k","n","v","l"}).
            var target = new DirectP2PInviteTargetHost(
                DeviceKey: "  dev-win-01  ",
                HostName: "  Studio-PC  ",
                VirtualIpv4: "10.126.126.2/24",
                LanIpv4: "192.168.1.88");
            var cfg = DirectP2PConfig.CreateProtected(
                networkName: "rdp2p-9f3a7c1e4b820d6a",
                plaintextNetworkSecret: "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
                label: "工作室");

            var uriWithHost = DirectP2PInviteUri.Format(cfg, "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8", includeCustomPeers: false, targetHost: target);
            var wireJson = Encoding.UTF8.GetString(Base64UrlDecodeUtf8(uriWithHost[DirectP2PInviteUri.UriPrefix.Length..]));
            using (var doc = JsonDocument.Parse(wireJson))
            {
                Equal(true, doc.RootElement.TryGetProperty("h", out var hElem));
                Equal("dev-win-01", hElem.GetProperty("k").GetString());
                Equal("Studio-PC", hElem.GetProperty("n").GetString());
                Equal("10.126.126.2", hElem.GetProperty("v").GetString());
                Equal("192.168.1.88", hElem.GetProperty("l").GetString());
            }

            var parsedWithHost = DirectP2PInviteUri.Parse(uriWithHost);
            Equal(true, parsedWithHost.TargetHost is not null);
            Equal("dev-win-01", parsedWithHost.TargetHost!.DeviceKey);
            Equal("Studio-PC", parsedWithHost.TargetHost.HostName);
            Equal("10.126.126.2", parsedWithHost.TargetHost.VirtualIpv4);
            Equal("192.168.1.88", parsedWithHost.TargetHost.LanIpv4);
            Equal("Studio-PC", parsedWithHost.TargetHost.DisplayTitle);

            // 2. Partial TargetHost omits null fields on the wire.
            var partialTarget = new DirectP2PInviteTargetHost(HostName: "Laptop-A", VirtualIpv4: "10.126.126.9");
            var partialUri = DirectP2PInviteUri.Format(parsedWithHost, partialTarget);
            var partialJson = Encoding.UTF8.GetString(Base64UrlDecodeUtf8(partialUri[DirectP2PInviteUri.UriPrefix.Length..]));
            using (var doc = JsonDocument.Parse(partialJson))
            {
                Equal(true, doc.RootElement.TryGetProperty("h", out var hElem));
                Equal(false, hElem.TryGetProperty("k", out _));
                Equal("Laptop-A", hElem.GetProperty("n").GetString());
                Equal("10.126.126.9", hElem.GetProperty("v").GetString());
                Equal(false, hElem.TryGetProperty("l", out _));
            }

            // 3. Empty TargetHost omits "h" completely; legacy payload without "h" parses with TargetHost == null.
            var emptyTargetUri = DirectP2PInviteUri.Format(parsedWithHost, new DirectP2PInviteTargetHost("  ", "", "127.0.0.1", "not-an-ip"));
            var emptyTargetJson = Encoding.UTF8.GetString(Base64UrlDecodeUtf8(emptyTargetUri[DirectP2PInviteUri.UriPrefix.Length..]));
            using (var doc = JsonDocument.Parse(emptyTargetJson))
            {
                Equal(false, doc.RootElement.TryGetProperty("h", out _));
            }

            var legacyUri = DirectP2PInviteUri.UriPrefix +
                Base64UrlEncodeUtf8("""{"v":1,"n":"rdp2p-9f3a7c1e4b820d6a","s":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8","l":"旧版本"}""");
            var legacyParsed = DirectP2PInviteUri.Parse(legacyUri);
            Equal<DirectP2PInviteTargetHost?>(null, legacyParsed.TargetHost);
            Equal("旧版本", legacyParsed.Label);

            // 4. Masked invite detection triggers exact friendly message before Base64Url decode.
            string[] maskedSamples =
            [
                DirectP2PInviteUri.MaskForDisplay(uriWithHost),
                "remotedesk://p2p/v1/eyJ2Ij••••••••N30",
                "remotedesk://p2p/v1/eyJ2Ij…N30",
                "remotedesk://p2p/v1/eyJ2Ij***N30",
                "••••••••",
                "prefix...***suffix",
            ];
            foreach (var sample in maskedSamples)
            {
                Equal(true, DirectP2PInviteUri.ContainsMaskedPlaceholder(sample));
                Equal(false, DirectP2PInviteUri.TryParse(sample, out var failedPayload, out var err));
                Equal<DirectP2PInvitePayload?>(null, failedPayload);
                Equal(DirectP2PInviteUri.MaskedInviteErrorMessage, err);
            }

            // Non-masked invalid Base64Url returns clean wording without "Base64Url".
            Equal(false, DirectP2PInviteUri.TryParse("remotedesk://p2p/v1/not+valid/base64=", out _, out var corruptErr));
            Equal(false, corruptErr!.Contains("Base64Url", StringComparison.OrdinalIgnoreCase));
        }),

        ("DirectP2PPeerDiscovery matches TargetHost by DeviceKey -> VirtualIpv4 -> LanIpv4 -> HostName priority", () =>
        {
            DirectP2PDiscoveredDevice MakeDev(string key, string display, string host, string vip, string? lan, bool online) =>
                new(
                    DeviceKey: key,
                    DisplayName: display,
                    Hostname: host,
                    VirtualIpv4: vip,
                    IsOnline: online,
                    IsPublicRelay: false,
                    ConnectionType: EasyTierManager.ConnectionTypeP2P,
                    LatencyMs: online ? 12 : null,
                    Protocol: "udp",
                    SunshineReady: online,
                    SunshinePort: 47989,
                    AgentPort: 47999,
                    SecurityPinRequired: false,
                    IsBeingControlled: false,
                    IsControllingOther: false,
                    ControlledByName: null,
                    SupportsLiteConsole: true,
                    LiteConsoleFilesEnabled: null,
                    LiteConsoleProcessesEnabled: null,
                    LiteConsoleTerminalEnabled: null,
                    LiveThumbnailEnabled: null,
                    ConsolePinRequired: null,
                    AgentVersion: "2.5.0",
                    HardwareSummary: null,
                    LastSeenUtc: 1_760_000_500,
                    LanIpv4: lan);

            var devA = MakeDev("key-a", "主力机", "HOST-A", "10.126.126.2", "192.168.1.2", online: false);
            var devB = MakeDev("key-b", "办公机", "HOST-B", "10.126.126.3", "192.168.1.3", online: true);
            var devC = MakeDev("key-c", "书房机", "HOST-C", "10.126.126.4", "192.168.1.4", online: true);
            var devD = MakeDev("key-d", "便携本", "HOST-D", "10.126.126.5", "192.168.1.5", online: true);
            var devDOffline = MakeDev("key-d-old", "便携本旧", "HOST-D", "10.126.126.6", "192.168.1.6", online: false);

            var devices = new[] { devDOffline, devD, devC, devB, devA };

            // 1. DeviceKey wins over VirtualIpv4 / LanIpv4 / HostName (even if offline).
            var match1 = DirectP2PPeerDiscovery.FindMatchingTargetHost(
                devices,
                new DirectP2PInviteTargetHost("KEY-A", "HOST-D", "10.126.126.3", "192.168.1.4"));
            Equal("key-a", match1?.DeviceKey);

            // 2. VirtualIpv4 wins over LanIpv4 / HostName.
            var match2 = DirectP2PPeerDiscovery.FindMatchingTargetHost(
                devices,
                new DirectP2PInviteTargetHost("key-missing", "HOST-D", "10.126.126.3/24", "192.168.1.4"));
            Equal("key-b", match2?.DeviceKey);

            // 3. LanIpv4 wins over HostName.
            var match3 = DirectP2PPeerDiscovery.FindMatchingTargetHost(
                devices,
                new DirectP2PInviteTargetHost("key-missing", "HOST-D", "10.126.126.99", "192.168.1.4"));
            Equal("key-c", match3?.DeviceKey);

            // 4. HostName matches and prefers online device on tie.
            var match4 = DirectP2PPeerDiscovery.FindMatchingTargetHost(
                devices,
                new DirectP2PInviteTargetHost("key-missing", "host-d", "10.126.126.99", "192.168.1.99"));
            Equal("key-d", match4?.DeviceKey);

            // 5. SyncedDeviceInfo overload obeys the same priority.
            var syncedList = devices.Select(d => d.ToSyncedDeviceInfo()).ToArray();
            var syncedMatch = DirectP2PPeerDiscovery.FindMatchingTargetHost(
                syncedList,
                new DirectP2PInviteTargetHost(LanIpv4: "192.168.1.4", HostName: "HOST-D"));
            Equal("key-c", syncedMatch?.DeviceKey);

            // 6. No match returns null.
            Equal<DirectP2PDiscoveredDevice?>(
                null,
                DirectP2PPeerDiscovery.FindMatchingTargetHost(devices, new DirectP2PInviteTargetHost(DeviceKey: "nope", HostName: "UNKNOWN")));
        }),

        ("DirectP2PQrHelper encodes and decodes QR codes across BGRA32, RGBA32, padded stride, alpha transparency, inverted, and embedded screenshots", () =>
        {
            var payload = DirectP2PInviteUri.Generate(
                label: "测试节点",
                peerUrls: ["tcp://public.easytier.cn:11010"],
                targetHost: new DirectP2PInviteTargetHost(
                    DeviceKey: "dev-qr-test-01",
                    HostName: "DESKTOP-QR",
                    VirtualIpv4: "10.126.126.18",
                    LanIpv4: "192.168.31.18"));
            var uri = DirectP2PInviteUri.Format(payload);

            // 1. Matrix generation has quiet zone border.
            var matrix = DirectP2PQrHelper.GenerateQrMatrix(uri, quietZone: 2);
            Equal(matrix.GetLength(0), matrix.GetLength(1));
            Equal(true, matrix.GetLength(0) >= 25);
            Equal(false, matrix[0, 0]);
            Equal(false, matrix[0, matrix.GetLength(1) - 1]);

            // 2. BGRA32 render -> decode round-trip.
            var bgra = DirectP2PQrHelper.RenderQrBgra32(uri, targetPixelSize: 280, quietZone: 2);
            Equal(bgra.Width * 4, bgra.Stride);
            Equal(bgra.Height * bgra.Stride, bgra.Pixels.Length);
            var decodedBgra = DirectP2PQrHelper.DecodeQrFromBgra32(bgra.Pixels, bgra.Width, bgra.Height);
            Equal(uri, decodedBgra);
            var roundTripped = DirectP2PInviteUri.Parse(decodedBgra!);
            Equal("dev-qr-test-01", roundTripped.TargetHost?.DeviceKey);
            Equal("DESKTOP-QR", roundTripped.TargetHost?.HostName);

            // 3. RGBA32 render -> decode round-trip.
            var rgba = DirectP2PQrHelper.RenderQrRgba32(uri, targetPixelSize: 260, quietZone: 2);
            var decodedRgba = DirectP2PQrHelper.DecodeQrFromRgba32(rgba.Pixels, rgba.Width, rgba.Height);
            Equal(uri, decodedRgba);

            // 4. Padded row stride decodes cleanly.
            var paddedStride = bgra.Stride + 12;
            var paddedBytes = new byte[bgra.Height * paddedStride];
            for (var y = 0; y < bgra.Height; y++)
            {
                Buffer.BlockCopy(bgra.Pixels, y * bgra.Stride, paddedBytes, y * paddedStride, bgra.Stride);
            }
            Equal(uri, DirectP2PQrHelper.DecodeQrFromBgra32(paddedBytes, bgra.Width, bgra.Height, paddedStride));

            // 5. Transparent-background RGBA QR (light pixels have alpha=0, RGB=0) decodes cleanly via white compositing.
            var transparentRgba = (byte[])rgba.Pixels.Clone();
            for (var i = 0; i < transparentRgba.Length; i += 4)
            {
                if (transparentRgba[i] > 200) // light pixel
                {
                    transparentRgba[i] = 0;
                    transparentRgba[i + 1] = 0;
                    transparentRgba[i + 2] = 0;
                    transparentRgba[i + 3] = 0;
                }
            }
            Equal(uri, DirectP2PQrHelper.DecodeQrFromRgba32(transparentRgba, rgba.Width, rgba.Height));

            // 6. Inverted (white-on-dark) QR decodes cleanly.
            var invertedBgra = DirectP2PQrHelper.RenderQrBgra32(
                uri,
                targetPixelSize: 260,
                quietZone: 2,
                darkR: 255, darkG: 255, darkB: 255,
                lightR: 18, lightG: 24, lightB: 38);
            Equal(uri, DirectP2PQrHelper.DecodeQrFromBgra32(invertedBgra.Pixels, invertedBgra.Width, invertedBgra.Height));

            // 7. QR embedded in a larger simulated screenshot canvas decodes cleanly.
            const int canvasW = 640;
            const int canvasH = 480;
            var canvas = new byte[canvasW * canvasH * 4];
            for (var i = 0; i < canvas.Length; i += 4)
            {
                canvas[i] = 240;
                canvas[i + 1] = 242;
                canvas[i + 2] = 245;
                canvas[i + 3] = 255;
            }
            const int offsetX = 180;
            const int offsetY = 90;
            for (var y = 0; y < bgra.Height; y++)
            {
                Buffer.BlockCopy(
                    bgra.Pixels,
                    y * bgra.Stride,
                    canvas,
                    ((offsetY + y) * canvasW + offsetX) * 4,
                    bgra.Stride);
            }
            Equal(uri, DirectP2PQrHelper.DecodeQrFromBgra32(canvas, canvasW, canvasH));

            // 8. Blank image and invalid args return null without throwing.
            Equal<string?>(null, DirectP2PQrHelper.DecodeQrFromBgra32(new byte[64 * 64 * 4], 64, 64));
            Equal<string?>(null, DirectP2PQrHelper.DecodeQrFromRgba32([], 0, 0));
            Equal<string?>(null, DirectP2PQrHelper.DecodeQrFromBgra32(new byte[10], 10, 10));
        }),
    ];

    private static string ReferenceHkdfSha256Hex(string networkName, string networkSecret)
    {
        var ikm = Encoding.UTF8.GetBytes(networkSecret);
        var salt = Encoding.UTF8.GetBytes("remotedesk:p2p:salt:v1:" + networkName);
        var info = Encoding.UTF8.GetBytes("remotedesk-p2p-agent-auth-v1");

        using var extractHmac = new HMACSHA256(salt);
        var prk = extractHmac.ComputeHash(ikm);

        var t1Input = new byte[info.Length + 1];
        Buffer.BlockCopy(info, 0, t1Input, 0, info.Length);
        t1Input[info.Length] = 0x01;

        using var expandHmac = new HMACSHA256(prk);
        var okm = expandHmac.ComputeHash(t1Input);
        return Convert.ToHexString(okm).ToLowerInvariant();
    }

    private static string Base64UrlEncodeUtf8(string text) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

    private static byte[] Base64UrlDecodeUtf8(string encoded)
    {
        var padded = encoded.Replace('-', '+').Replace('_', '/');
        var remainder = padded.Length % 4;
        if (remainder == 2)
            padded += "==";
        else if (remainder == 3)
            padded += "=";
        return Convert.FromBase64String(padded);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}

using RemoteDesk;

internal static class LinuxPrivacyScreenChecks
{
    public static IEnumerable<(string Name, Action Run)> CreateTests(string tempRoot)
    {
        yield return ("LinuxPrivacyScreenController parses xrandr verbose/query active outputs and builds safe brightness args", () =>
        {
            const string verboseOutput = """
Screen 0: minimum 320 x 200, current 3840 x 1080, maximum 16384 x 16384
eDP-1 connected primary 1920x1080+0+0 (0x45) normal (normal left inverted right x axis y axis) 344mm x 193mm
        Identifier: 0x42
        Timestamp:  12345
        CRTC:       0
        Brightness: 0.75
  1920x1080 (0x45) 141.000MHz -HSync -VSync *current +preferred
HDMI-1 connected 1920x1080+1920+0 (0x46) normal
        CRTC:       1
        Brightness: 1.0
  1920x1080 (0x46) 148.500MHz +HSync +VSync *current
DP-1 disconnected (normal left inverted right x axis y axis)
DP-2 connected (normal left inverted right x axis y axis)
        Brightness: 1.0
  1920x1080 (0x47) 148.500MHz +HSync +VSync
""";

            var outputs = LinuxPrivacyScreenController.ParseXrandrActiveOutputs(verboseOutput);
            Equal(2, outputs.Count);
            Equal("eDP-1", outputs[0].OutputName);
            Equal(0.75, outputs[0].OriginalBrightness);
            Equal("HDMI-1", outputs[1].OutputName);
            Equal(1.0, outputs[1].OriginalBrightness);

            // Fallback --query output without Brightness line defaults to 1.0
            const string queryOutput = """
Screen 0: minimum 8 x 8, current 2560 x 1440, maximum 32767 x 32767
DP-0 connected primary 2560x1440+0+0 (normal left inverted right x axis y axis) 600mm x 340mm
   2560x1440    144.00*+  60.00
""";
            var queryOutputs = LinuxPrivacyScreenController.ParseXrandrActiveOutputs(queryOutput);
            Equal(1, queryOutputs.Count);
            Equal("DP-0", queryOutputs[0].OutputName);
            Equal(1.0, queryOutputs[0].OriginalBrightness);

            // Zero or NaN brightness must normalize to safe 1.0 on restore so screen never stays black
            Equal(1.0, LinuxPrivacyScreenController.NormalizeRestoreBrightness(0.0));
            Equal(1.0, LinuxPrivacyScreenController.NormalizeRestoreBrightness(double.NaN));
            Equal(0.85, LinuxPrivacyScreenController.NormalizeRestoreBrightness(0.85));

            var dimArgs = LinuxPrivacyScreenController.BuildXrandrBrightnessArgs("eDP-1", 0.0);
            AssertTrue(dimArgs.SequenceEqual(["--output", "eDP-1", "--brightness", "0"]));
            var restoreArgs = LinuxPrivacyScreenController.BuildXrandrBrightnessArgs("eDP-1", 0.75);
            AssertTrue(restoreArgs.SequenceEqual(["--output", "eDP-1", "--brightness", "0.75"]));
        });

        yield return ("LinuxPrivacyScreenController parses ddcutil detect and terse/verbose VCP 10 brightness", () =>
        {
            const string detectOutput = """
Display 1
   I2C bus:  /dev/i2c-4
   DRM connector: card1-DP-1
Invalid display
   I2C bus:  /dev/i2c-5
Display 2
   I2C bus:  /dev/i2c-6
""";
            var displays = LinuxPrivacyScreenController.ParseDdcutilDetectDisplays(detectOutput);
            Equal(2, displays.Count);
            Equal(1, displays[0]);
            Equal(2, displays[1]);

            AssertTrue(LinuxPrivacyScreenController.TryParseDdcutilBrightness("VCP 10 C 65 100", out var cur1, out var max1));
            Equal(65, cur1);
            Equal(100, max1);

            AssertTrue(LinuxPrivacyScreenController.TryParseDdcutilBrightness(
                "VCP code 0x10 (Brightness                    ): current value =    42, max value =   100",
                out var cur2,
                out var max2));
            Equal(42, cur2);
            Equal(100, max2);

            Equal(false, LinuxPrivacyScreenController.TryParseDdcutilBrightness("Invalid output", out _, out _));
        });

        yield return ("LinuxPrivacyScreenController dims and restores sysfs backlights in temp dir and checks evdev keybits", () =>
        {
            var backlightRoot = Path.Combine(tempRoot, "linux-backlight");
            var devDir = Path.Combine(backlightRoot, "intel_backlight");
            Directory.CreateDirectory(devDir);
            var brightnessPath = Path.Combine(devDir, "brightness");
            var maxPath = Path.Combine(devDir, "max_brightness");
            File.WriteAllText(brightnessPath, "750");
            File.WriteAllText(maxPath, "1000");

            var dimmed = LinuxPrivacyScreenController.DimBacklightsInDirectory(backlightRoot);
            Equal(1, dimmed.Count);
            Equal("intel_backlight", dimmed[0].DeviceName);
            Equal(750, dimmed[0].OriginalBrightness);
            Equal(1000, dimmed[0].MaxBrightness);
            Equal("0", File.ReadAllText(brightnessPath).Trim());

            var restoredCount = LinuxPrivacyScreenController.RestoreBacklights(dimmed);
            Equal(1, restoredCount);
            Equal("750", File.ReadAllText(brightnessPath).Trim());

            // Evdev capability bitmask check (KEY_END = 107 -> word 1 bit 43 on 64-bit)
            var keyEndBit = 1UL << (107 - 64);
            var capsWithEnd = $"{keyEndBit:x} 0";
            AssertTrue(LinuxPrivacyScreenController.HasEvdevKeyCapability(capsWithEnd, 107, wordBits: 64));
            Equal(false, LinuxPrivacyScreenController.HasEvdevKeyCapability("0 0", 107, wordBits: 64));
        });

        yield return ("LinuxPrivacyOverrideStateStore persists atomically, prevents clobbering on SaveIfAbsent, and recovers crash snapshot", () =>
        {
            var stateDir = Path.Combine(tempRoot, "linux-privacy-state");
            var statePath = LinuxPrivacyOverrideStateStore.GetDefaultStatePath(stateDir);

            var backlightRoot = Path.Combine(tempRoot, "linux-backlight-recover");
            var devDir = Path.Combine(backlightRoot, "amdgpu_bl0");
            Directory.CreateDirectory(devDir);
            var brightnessPath = Path.Combine(devDir, "brightness");
            File.WriteAllText(brightnessPath, "0");

            var original = new LinuxPrivacyOverrideSnapshot(
                XrandrOutputs: [new LinuxXrandrBrightnessEntry("eDP-1", 0.8)],
                Backlights: [new LinuxBacklightEntry("amdgpu_bl0", brightnessPath, 180, 255)],
                DdcDisplays: []);

            AssertTrue(LinuxPrivacyOverrideStateStore.SaveIfAbsent(statePath, original));

            // Second SaveIfAbsent (simulating duplicate enable with brightness=0) must NOT clobber original
            var duplicate = new LinuxPrivacyOverrideSnapshot(
                XrandrOutputs: [new LinuxXrandrBrightnessEntry("eDP-1", 0.0)],
                Backlights: [new LinuxBacklightEntry("amdgpu_bl0", brightnessPath, 0, 255)],
                DdcDisplays: []);
            Equal(false, LinuxPrivacyOverrideStateStore.SaveIfAbsent(statePath, duplicate));

            var loaded = LinuxPrivacyOverrideStateStore.TryLoad(statePath);
            AssertTrue(loaded is not null);
            Equal(0.8, loaded!.XrandrOutputs[0].OriginalBrightness);
            Equal(180, loaded.Backlights[0].OriginalBrightness);

            // Startup crash recovery restores sysfs backlight and removes state file
            using var controller = new LinuxPrivacyScreenController(statePathOverride: statePath, backlightRootOverride: backlightRoot);
            var recovered = controller.RecoverLeftoverSnapshotAsync().GetAwaiter().GetResult();
            Equal(true, recovered);
            Equal("180", File.ReadAllText(brightnessPath).Trim());
            Equal(false, File.Exists(statePath));
            Equal(false, controller.IsEnabled);

            // Non-Linux / safe-fail behavior check: Wayland constant messages remain intact & controller fails cleanly without mutating state
            Equal("LINUX_PRIVACY_WAYLAND_NO_BACKLIGHT", LinuxPrivacyScreenController.WaylandNoBacklightError);
            Equal("LINUX_PRIVACY_BACKGROUND_UNSUPPORTED", LinuxPrivacyScreenController.PrivacyBackgroundUnsupportedError);
            AssertTrue(LinuxPrivacyScreenController.WaylandNoBacklightMessage.Contains("DPMS", StringComparison.Ordinal));
            if (!OperatingSystem.IsLinux())
            {
                var nonLinuxRes = controller.SetPrivacyAsync(enabled: true).GetAwaiter().GetResult();
                Equal(false, nonLinuxRes.Ok);
                Equal(false, nonLinuxRes.Enabled);
                Equal("PLATFORM_UNSUPPORTED", nonLinuxRes.Error);
            }
        });
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    private static void AssertTrue(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Expected condition to be true.");
    }
}

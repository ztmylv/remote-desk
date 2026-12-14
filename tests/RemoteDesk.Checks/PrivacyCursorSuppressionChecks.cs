namespace RemoteDesk;

internal static class PrivacyCursorSuppressionChecks
{
    public static IReadOnlyList<(string Name, Action Run)> CreateTests() =>
    [
        ("PrivacyCursorSuppressionGuard rejects null delegate dependencies", () =>
        {
            Throws<ArgumentNullException>(() => new PrivacyCursorSuppressionGuard(null!, _ => true, () => true));
            Throws<ArgumentNullException>(() => new PrivacyCursorSuppressionGuard(() => true, null!, () => true));
            Throws<ArgumentNullException>(() => new PrivacyCursorSuppressionGuard(() => true, _ => true, null!));
        }),

        ("PrivacyCursorSuppressionGuard hides once on double-enable, restores cleanly on disable, and makes double-disable a no-op", () =>
        {
            var calls = new List<string>();
            using var guard = new PrivacyCursorSuppressionGuard(
                initialize: () =>
                {
                    calls.Add("init");
                    return true;
                },
                setSystemCursorVisible: visible =>
                {
                    calls.Add(visible ? "show" : "hide");
                    return true;
                },
                uninitialize: () =>
                {
                    calls.Add("uninit");
                    return true;
                });

            // Read-only state queries do not invoke native callbacks.
            Equal(false, guard.IsCursorHidden);
            Equal(false, guard.IsMagnifierInitialized);
            Equal(0, calls.Count);

            // Restore before any hide is a safe no-op.
            Equal(true, guard.Restore());
            Equal(0, calls.Count);

            // First enable initializes magnifier and hides cursor once.
            Equal(true, guard.TryHide());
            Equal(true, guard.IsCursorHidden);
            Equal(true, guard.IsMagnifierInitialized);
            Equal("init|hide", string.Join('|', calls));

            // Second enable is idempotent and does not repeat native calls.
            Equal(true, guard.TryHide());
            Equal(true, guard.IsCursorHidden);
            Equal(true, guard.IsMagnifierInitialized);
            Equal("init|hide", string.Join('|', calls));

            // Disable shows cursor and uninitializes magnifier in order.
            Equal(true, guard.Restore());
            Equal(false, guard.IsCursorHidden);
            Equal(false, guard.IsMagnifierInitialized);
            Equal("init|hide|show|uninit", string.Join('|', calls));

            // Double-disable and Dispose are safe no-ops.
            Equal(true, guard.Restore());
            guard.Dispose();
            Equal("init|hide|show|uninit", string.Join('|', calls));

            // Re-enabling after disable starts a fresh lifecycle cleanly.
            Equal(true, guard.TryHide());
            Equal(true, guard.Restore());
            Equal("init|hide|show|uninit|init|hide|show|uninit", string.Join('|', calls));
        }),

        ("PrivacyCursorSuppressionGuard degrades gracefully when MagInitialize fails or throws without calling MagUninitialize", () =>
        {
            var calls = new List<string>();
            var mode = 0; // 0 = return false, 1 = throw DllNotFoundException, 2 = succeed
            using var guard = new PrivacyCursorSuppressionGuard(
                initialize: () =>
                {
                    calls.Add("init");
                    if (mode == 1)
                        throw new DllNotFoundException("Magnification.dll missing");
                    return mode == 2;
                },
                setSystemCursorVisible: visible =>
                {
                    calls.Add(visible ? "show" : "hide");
                    return true;
                },
                uninitialize: () =>
                {
                    calls.Add("uninit");
                    return true;
                });

            // Case 1: MagInitialize returns false.
            Equal(false, guard.TryHide());
            Equal(false, guard.IsCursorHidden);
            Equal(false, guard.IsMagnifierInitialized);
            Equal("init", string.Join('|', calls));
            Equal(true, guard.Restore());
            Equal("init", string.Join('|', calls));

            // Case 2: MagInitialize throws DllNotFoundException.
            mode = 1;
            Equal(false, guard.TryHide());
            Equal(false, guard.IsCursorHidden);
            Equal(false, guard.IsMagnifierInitialized);
            Equal("init|init", string.Join('|', calls));
            Equal(true, guard.Restore());
            Equal("init|init", string.Join('|', calls));

            // Case 3: Subsequent enable succeeds once Magnification API is available.
            mode = 2;
            Equal(true, guard.TryHide());
            Equal(true, guard.IsCursorHidden);
            Equal(true, guard.IsMagnifierInitialized);
            Equal("init|init|init|hide", string.Join('|', calls));
            Equal(true, guard.Restore());
            Equal("init|init|init|hide|show|uninit", string.Join('|', calls));
        }),

        ("PrivacyCursorSuppressionGuard rolls back via MagUninitialize when MagShowSystemCursor(false) fails or throws", () =>
        {
            var calls = new List<string>();
            var throwOnHide = false;
            var throwOnUninit = false;
            using var guard = new PrivacyCursorSuppressionGuard(
                initialize: () =>
                {
                    calls.Add("init");
                    return true;
                },
                setSystemCursorVisible: visible =>
                {
                    calls.Add(visible ? "show" : "hide");
                    if (!visible && throwOnHide)
                        throw new EntryPointNotFoundException("MagShowSystemCursor");
                    return false;
                },
                uninitialize: () =>
                {
                    calls.Add("uninit");
                    if (throwOnUninit)
                        throw new InvalidOperationException("uninit error");
                    return true;
                });

            // Case 1: MagShowSystemCursor(false) returns false -> immediate MagUninitialize rollback.
            Equal(false, guard.TryHide());
            Equal(false, guard.IsCursorHidden);
            Equal(false, guard.IsMagnifierInitialized);
            Equal("init|hide|uninit", string.Join('|', calls));

            // Restore after rollback must not double-uninitialize.
            Equal(true, guard.Restore());
            Equal("init|hide|uninit", string.Join('|', calls));

            // Case 2: MagShowSystemCursor(false) throws and rollback MagUninitialize also throws -> still non-throwing & clean state.
            throwOnHide = true;
            throwOnUninit = true;
            Equal(false, guard.TryHide());
            Equal(false, guard.IsCursorHidden);
            Equal(false, guard.IsMagnifierInitialized);
            Equal("init|hide|uninit|init|hide|uninit", string.Join('|', calls));
            Equal(true, guard.Restore());
            Equal("init|hide|uninit|init|hide|uninit", string.Join('|', calls));
        }),

        ("PrivacyCursorSuppressionGuard always attempts MagUninitialize on Restore/Dispose even if MagShowSystemCursor(true) fails or throws", () =>
        {
            var calls = new List<string>();
            var throwOnShow = false;
            var uninitResult = true;
            var guard = new PrivacyCursorSuppressionGuard(
                initialize: () =>
                {
                    calls.Add("init");
                    return true;
                },
                setSystemCursorVisible: visible =>
                {
                    calls.Add(visible ? "show" : "hide");
                    if (visible)
                    {
                        if (throwOnShow)
                            throw new InvalidOperationException("show failed");
                        return false;
                    }
                    return true;
                },
                uninitialize: () =>
                {
                    calls.Add("uninit");
                    return uninitResult;
                });

            // Case 1: show(true) returns false -> still calls uninit and clears state.
            Equal(true, guard.TryHide());
            Equal(false, guard.Restore());
            Equal(false, guard.IsCursorHidden);
            Equal(false, guard.IsMagnifierInitialized);
            Equal("init|hide|show|uninit", string.Join('|', calls));

            // Case 2: show(true) throws during simulated exception rollback / Dispose -> still calls uninit and does not throw.
            throwOnShow = true;
            uninitResult = false;
            Equal(true, guard.TryHide());
            try
            {
                throw new InvalidOperationException("simulated curtain enable failure");
            }
            catch (InvalidOperationException)
            {
                Equal(false, guard.Restore());
            }
            Equal(false, guard.IsCursorHidden);
            Equal(false, guard.IsMagnifierInitialized);
            Equal("init|hide|show|uninit|init|hide|show|uninit", string.Join('|', calls));

            // Subsequent Dispose after rollback is a safe no-op.
            guard.Dispose();
            Equal("init|hide|show|uninit|init|hide|show|uninit", string.Join('|', calls));
        }),
    ];

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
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

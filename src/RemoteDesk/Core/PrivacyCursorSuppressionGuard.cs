namespace RemoteDesk;

/// <summary>
/// Coordinates process-scoped hardware cursor suppression (e.g. Windows Magnification API)
/// while the privacy curtain is active, guaranteeing idempotency, failure rollback,
/// and non-throwing restoration across all exit paths.
/// </summary>
internal sealed class PrivacyCursorSuppressionGuard : IDisposable
{
    private readonly object _sync = new();
    private readonly Func<bool> _initialize;
    private readonly Func<bool, bool> _setSystemCursorVisible;
    private readonly Func<bool> _uninitialize;

    private bool _magnifierInitialized;
    private bool _cursorHidden;

    public PrivacyCursorSuppressionGuard(
        Func<bool> initialize,
        Func<bool, bool> setSystemCursorVisible,
        Func<bool> uninitialize)
    {
        ArgumentNullException.ThrowIfNull(initialize);
        ArgumentNullException.ThrowIfNull(setSystemCursorVisible);
        ArgumentNullException.ThrowIfNull(uninitialize);

        _initialize = initialize;
        _setSystemCursorVisible = setSystemCursorVisible;
        _uninitialize = uninitialize;
    }

    public bool IsCursorHidden
    {
        get
        {
            lock (_sync)
                return _cursorHidden;
        }
    }

    public bool IsMagnifierInitialized
    {
        get
        {
            lock (_sync)
                return _magnifierInitialized;
        }
    }

    /// <summary>
    /// Best-effort hides the physical system cursor. Never throws; rolls back magnifier
    /// initialization immediately if hiding the cursor fails.
    /// </summary>
    public bool TryHide()
    {
        lock (_sync)
        {
            if (_cursorHidden)
                return true;

            if (!_magnifierInitialized)
            {
                if (!SafeInvoke(_initialize))
                    return false;

                _magnifierInitialized = true;
            }

            if (SafeInvoke(() => _setSystemCursorVisible(false)))
            {
                _cursorHidden = true;
                return true;
            }

            SafeInvoke(_uninitialize);
            _magnifierInitialized = false;
            _cursorHidden = false;
            return false;
        }
    }

    /// <summary>
    /// Best-effort restores cursor visibility and tears down the magnifier runtime.
    /// Idempotent and non-throwing.
    /// </summary>
    public bool Restore()
    {
        lock (_sync)
        {
            if (!_cursorHidden && !_magnifierInitialized)
                return true;

            var showOk = true;
            if (_cursorHidden)
                showOk = SafeInvoke(() => _setSystemCursorVisible(true));

            var uninitOk = true;
            if (_magnifierInitialized)
                uninitOk = SafeInvoke(_uninitialize);

            _cursorHidden = false;
            _magnifierInitialized = false;
            return showOk && uninitOk;
        }
    }

    public void Dispose()
    {
        Restore();
    }

    private static bool SafeInvoke(Func<bool> action)
    {
        try
        {
            return action();
        }
        catch
        {
            return false;
        }
    }
}

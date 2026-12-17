namespace RemoteDesk;

internal readonly record struct PrivacyScreenState(bool Enabled, bool Unconfirmed = false)
{
    public string Label => Unconfirmed ? "防窥待确认" : Enabled ? "防窥中" : "防窥";
    public bool NeedsProbe => Enabled || Unconfirmed;

    public PrivacyScreenState Observe(bool? observed) =>
        observed is bool value ? new(value) : this with { Unconfirmed = true };

    public static string FailureMessage(bool requested, AgentPrivacyResultDto result, bool? observed)
    {
        // Older Windows agents guessed that an unreachable pipe meant the screen was locked.
        if (result.Error is not ("BRIDGE_UNAVAILABLE" or "NETWORK_ERROR"))
            return result.Message ?? "防窥黑屏切换失败";

        if (observed is null) return "防窥状态未确认，请稍后刷新";
        if (observed == requested) return requested ? "已确认防窥开启" : "已确认防窥关闭";
        return requested ? "未能开启防窥，当前已关闭" : "未能关闭防窥，当前仍开启";
    }
}

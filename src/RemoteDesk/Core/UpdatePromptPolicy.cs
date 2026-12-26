using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RemoteDesk;

internal enum UpdatePromptDecision
{
    NoUpdate,
    SuppressedByAutoCheckDisabled,
    SuppressedByIgnoredVersion,
    SuppressedForSession,
    DeferUntilIdle,
    PromptNow,
}

internal sealed record UpdatePromptContext(
    string CurrentVersion,
    string? LatestVersion,
    bool AutoCheckUpdates,
    string? IgnoredUpdateVersion,
    string? DismissedSessionVersion,
    bool IsManualCheck,
    bool IsStreamingActive,
    bool IsWindowMinimizedOrBackground);

internal sealed record UpdatePromptEvaluation(
    UpdatePromptDecision Decision,
    bool ShouldShowModal,
    bool ShouldDeferPrompt,
    bool ShowUpdateBadge,
    bool WasPreviouslyIgnored,
    string? NormalizedLatestVersion);

internal enum ReleaseNoteBlockKind
{
    Heading,
    BulletItem,
    Paragraph,
    Callout,
}

internal enum ReleaseNoteCalloutTone
{
    Info,
    Tip,
    Warning,
}

internal sealed record ReleaseNoteSpan(
    string Text,
    bool IsBold = false,
    bool IsCode = false);

internal sealed record ReleaseNoteBlock(
    ReleaseNoteBlockKind Kind,
    IReadOnlyList<ReleaseNoteSpan> Spans,
    int HeadingLevel = 0,
    string? BulletMarker = null,
    ReleaseNoteCalloutTone CalloutTone = ReleaseNoteCalloutTone.Info,
    string? CalloutTitle = null)
{
    public string PlainText => string.Concat(Spans.Select(s => s.Text));
}

internal sealed record ParsedReleaseNotes(
    IReadOnlyList<ReleaseNoteBlock> Blocks,
    bool WasTruncated,
    bool IsFallbackPlainText)
{
    public bool IsEmpty => Blocks.Count == 0;
}

internal static partial class UpdatePromptPolicy
{
    private const int DefaultMaxBlocks = 40;
    private const int MaxFallbackPlainTextLength = 600;

    private static readonly string[] AppendixHeadingKeywords =
    [
        "full changelog",
        "checksum",
        "checksums",
        "sha256",
        "sha-256",
        "sha256sums",
        "file hashes",
        "artifact hashes",
        "校验和",
        "校验值",
        "文件校验",
        "附件校验",
        "安装包校验",
        "文件哈希",
        "完整变更日志",
        "完整更新记录",
    ];

    public static bool ShouldRunAutomaticCheck(bool autoCheckUpdates) => autoCheckUpdates;

    public static string? NormalizeVersionTag(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();
        if (trimmed.Length > 1 && trimmed[0] is 'v' or 'V' && trimmed[1] is >= '0' and <= '9')
            return trimmed[1..];

        return trimmed;
    }

    public static bool IsVersionIgnored(string? latestVersion, string? ignoredVersion) =>
        IsCoveredByRecordedVersion(latestVersion, ignoredVersion);

    public static bool IsDismissedInSession(string? latestVersion, string? dismissedSessionVersion) =>
        IsCoveredByRecordedVersion(latestVersion, dismissedSessionVersion);

    public static UpdatePromptEvaluation Evaluate(UpdatePromptContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!AppUpdateService.IsNewerVersion(context.CurrentVersion, context.LatestVersion))
        {
            return new UpdatePromptEvaluation(
                Decision: UpdatePromptDecision.NoUpdate,
                ShouldShowModal: false,
                ShouldDeferPrompt: false,
                ShowUpdateBadge: false,
                WasPreviouslyIgnored: false,
                NormalizedLatestVersion: NormalizeVersionTag(context.LatestVersion));
        }

        var normalizedLatest = NormalizeVersionTag(context.LatestVersion);
        var wasIgnored = IsVersionIgnored(context.LatestVersion, context.IgnoredUpdateVersion);

        if (context.IsManualCheck)
        {
            return new UpdatePromptEvaluation(
                Decision: UpdatePromptDecision.PromptNow,
                ShouldShowModal: true,
                ShouldDeferPrompt: false,
                ShowUpdateBadge: !wasIgnored,
                WasPreviouslyIgnored: wasIgnored,
                NormalizedLatestVersion: normalizedLatest);
        }

        if (!context.AutoCheckUpdates)
        {
            return new UpdatePromptEvaluation(
                Decision: UpdatePromptDecision.SuppressedByAutoCheckDisabled,
                ShouldShowModal: false,
                ShouldDeferPrompt: false,
                ShowUpdateBadge: false,
                WasPreviouslyIgnored: wasIgnored,
                NormalizedLatestVersion: normalizedLatest);
        }

        if (wasIgnored)
        {
            return new UpdatePromptEvaluation(
                Decision: UpdatePromptDecision.SuppressedByIgnoredVersion,
                ShouldShowModal: false,
                ShouldDeferPrompt: false,
                ShowUpdateBadge: false,
                WasPreviouslyIgnored: true,
                NormalizedLatestVersion: normalizedLatest);
        }

        if (IsDismissedInSession(context.LatestVersion, context.DismissedSessionVersion))
        {
            return new UpdatePromptEvaluation(
                Decision: UpdatePromptDecision.SuppressedForSession,
                ShouldShowModal: false,
                ShouldDeferPrompt: false,
                ShowUpdateBadge: true,
                WasPreviouslyIgnored: false,
                NormalizedLatestVersion: normalizedLatest);
        }

        if (context.IsStreamingActive || context.IsWindowMinimizedOrBackground)
        {
            return new UpdatePromptEvaluation(
                Decision: UpdatePromptDecision.DeferUntilIdle,
                ShouldShowModal: false,
                ShouldDeferPrompt: true,
                ShowUpdateBadge: true,
                WasPreviouslyIgnored: false,
                NormalizedLatestVersion: normalizedLatest);
        }

        return new UpdatePromptEvaluation(
            Decision: UpdatePromptDecision.PromptNow,
            ShouldShowModal: true,
            ShouldDeferPrompt: false,
            ShowUpdateBadge: true,
            WasPreviouslyIgnored: false,
            NormalizedLatestVersion: normalizedLatest);
    }

    public static bool ShouldPromptForUpdate(UpdatePromptContext context) =>
        Evaluate(context).ShouldShowModal;

    public static bool ShouldPromptForUpdate(
        string currentVersion,
        string? latestVersion,
        bool autoCheckUpdates,
        string? ignoredUpdateVersion,
        string? dismissedSessionVersion,
        bool isManualCheck,
        bool isStreamingActive,
        bool isWindowMinimizedOrBackground,
        out UpdatePromptEvaluation evaluation)
    {
        evaluation = Evaluate(new UpdatePromptContext(
            CurrentVersion: currentVersion,
            LatestVersion: latestVersion,
            AutoCheckUpdates: autoCheckUpdates,
            IgnoredUpdateVersion: ignoredUpdateVersion,
            DismissedSessionVersion: dismissedSessionVersion,
            IsManualCheck: isManualCheck,
            IsStreamingActive: isStreamingActive,
            IsWindowMinimizedOrBackground: isWindowMinimizedOrBackground));
        return evaluation.ShouldShowModal;
    }

    public static ParsedReleaseNotes ParseReleaseNotes(string? rawNotes, int maxBlocks = DefaultMaxBlocks)
    {
        if (string.IsNullOrWhiteSpace(rawNotes))
            return new ParsedReleaseNotes([], WasTruncated: false, IsFallbackPlainText: false);

        var safeMaxBlocks = Math.Max(1, maxBlocks);
        var normalized = NormalizeRawMarkdown(rawNotes);
        if (string.IsNullOrWhiteSpace(normalized))
            return new ParsedReleaseNotes([], WasTruncated: false, IsFallbackPlainText: false);

        var cleaned = HtmlCommentRegex().Replace(normalized, string.Empty);
        cleaned = DetailsBlockRegex().Replace(cleaned, string.Empty);

        var lines = cleaned.Split('\n');
        var blocks = new List<ReleaseNoteBlock>();
        var truncated = false;
        int? skippingAppendixLevel = null;

        var i = 0;
        while (i < lines.Length)
        {
            var rawLine = lines[i];
            var trimmed = rawLine.Trim();

            if (trimmed.Length == 0)
            {
                i++;
                continue;
            }

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                var fenceLines = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    fenceLines.Add(lines[i]);
                    i++;
                }
                if (i < lines.Length)
                    i++;

                if (skippingAppendixLevel is not null || IsVerboseHashOrEmptyCodeBlock(fenceLines))
                    continue;

                var snippet = string.Join('\n', fenceLines.Select(l => l.TrimEnd()).Where(l => l.Length > 0).Take(6));
                if (!string.IsNullOrWhiteSpace(snippet))
                {
                    if (!TryAddBlock(blocks, safeMaxBlocks, new ReleaseNoteBlock(
                            ReleaseNoteBlockKind.Paragraph,
                            [new ReleaseNoteSpan(snippet, IsCode: true)]), ref truncated))
                    {
                        break;
                    }
                }
                continue;
            }

            var headingMatch = HeadingRegex().Match(trimmed);
            if (headingMatch.Success)
            {
                var level = headingMatch.Groups[1].Value.Length;
                var headingText = StripTrailingHashes(headingMatch.Groups[2].Value).Trim();
                i++;

                if (skippingAppendixLevel is not null && level <= skippingAppendixLevel.Value)
                    skippingAppendixLevel = null;

                if (IsAppendixHeading(headingText))
                {
                    skippingAppendixLevel = level;
                    continue;
                }

                if (skippingAppendixLevel is not null || string.IsNullOrWhiteSpace(headingText))
                    continue;

                var spans = ParseInlineSpans(headingText);
                if (spans.Count > 0 && !TryAddBlock(blocks, safeMaxBlocks, new ReleaseNoteBlock(
                        ReleaseNoteBlockKind.Heading,
                        spans,
                        HeadingLevel: level), ref truncated))
                {
                    break;
                }
                continue;
            }

            if (skippingAppendixLevel is not null)
            {
                i++;
                continue;
            }

            if (IsHorizontalRule(trimmed) || IsBoilerplateLine(trimmed))
            {
                i++;
                continue;
            }

            if (trimmed.StartsWith('>'))
            {
                var quoteLines = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    var stripped = lines[i].TrimStart()[1..];
                    if (stripped.StartsWith(' '))
                        stripped = stripped[1..];
                    quoteLines.Add(stripped.Trim());
                    i++;
                }

                var callout = BuildCalloutBlock(quoteLines);
                if (callout is not null && !TryAddBlock(blocks, safeMaxBlocks, callout, ref truncated))
                    break;
                continue;
            }

            var unorderedMatch = UnorderedBulletRegex().Match(rawLine);
            if (unorderedMatch.Success)
            {
                var itemText = unorderedMatch.Groups[1].Value.Trim();
                i++;
                if (IsBoilerplateLine(itemText))
                    continue;

                var spans = ParseInlineSpans(itemText);
                if (spans.Count > 0 && !TryAddBlock(blocks, safeMaxBlocks, new ReleaseNoteBlock(
                        ReleaseNoteBlockKind.BulletItem,
                        spans,
                        BulletMarker: "•"), ref truncated))
                {
                    break;
                }
                continue;
            }

            var orderedMatch = OrderedBulletRegex().Match(rawLine);
            if (orderedMatch.Success)
            {
                var marker = orderedMatch.Groups[1].Value + ".";
                var itemText = orderedMatch.Groups[2].Value.Trim();
                i++;
                if (IsBoilerplateLine(itemText))
                    continue;

                var spans = ParseInlineSpans(itemText);
                if (spans.Count > 0 && !TryAddBlock(blocks, safeMaxBlocks, new ReleaseNoteBlock(
                        ReleaseNoteBlockKind.BulletItem,
                        spans,
                        BulletMarker: marker), ref truncated))
                {
                    break;
                }
                continue;
            }

            var paragraphParts = new List<string>();
            while (i < lines.Length)
            {
                var current = lines[i];
                var currentTrimmed = current.Trim();
                if (currentTrimmed.Length == 0 ||
                    currentTrimmed.StartsWith("```", StringComparison.Ordinal) ||
                    currentTrimmed.StartsWith('>') ||
                    HeadingRegex().IsMatch(currentTrimmed) ||
                    UnorderedBulletRegex().IsMatch(current) ||
                    OrderedBulletRegex().IsMatch(current) ||
                    IsHorizontalRule(currentTrimmed) ||
                    IsBoilerplateLine(currentTrimmed))
                {
                    break;
                }

                paragraphParts.Add(currentTrimmed);
                i++;
            }

            if (paragraphParts.Count > 0)
            {
                var merged = string.Join(" ", paragraphParts);
                var spans = ParseInlineSpans(merged);
                if (spans.Count > 0 && !TryAddBlock(blocks, safeMaxBlocks, new ReleaseNoteBlock(
                        ReleaseNoteBlockKind.Paragraph,
                        spans), ref truncated))
                {
                    break;
                }
            }
            else
            {
                i++;
            }
        }

        if (blocks.Count == 0)
        {
            var fallbackText = BuildFallbackPlainText(normalized);
            if (!string.IsNullOrWhiteSpace(fallbackText))
            {
                return new ParsedReleaseNotes(
                    [new ReleaseNoteBlock(ReleaseNoteBlockKind.Paragraph, [new ReleaseNoteSpan(fallbackText)])],
                    WasTruncated: fallbackText.EndsWith("…", StringComparison.Ordinal),
                    IsFallbackPlainText: true);
            }
        }

        return new ParsedReleaseNotes(blocks, WasTruncated: truncated, IsFallbackPlainText: false);
    }

    public static string FormatPlainSummary(string? rawNotes, int maxLines = 5, int maxChars = 360)
    {
        if (string.IsNullOrWhiteSpace(rawNotes))
            return string.Empty;

        var parsed = ParseReleaseNotes(rawNotes, maxBlocks: Math.Max(maxLines * 2, 10));
        if (parsed.IsEmpty)
            return string.Empty;

        var safeMaxLines = Math.Max(1, maxLines);
        var safeMaxChars = Math.Max(32, maxChars);

        var renderedLines = new List<string>(safeMaxLines);
        foreach (var block in parsed.Blocks)
        {
            var text = block.PlainText.Trim();
            if (text.Length == 0)
                continue;

            var line = block.Kind switch
            {
                ReleaseNoteBlockKind.BulletItem => $"{block.BulletMarker ?? "•"} {text}",
                ReleaseNoteBlockKind.Callout => string.IsNullOrEmpty(block.CalloutTitle)
                    ? text
                    : $"[{block.CalloutTitle}] {text}",
                _ => text,
            };

            renderedLines.Add(line);
            if (renderedLines.Count >= safeMaxLines)
                break;
        }

        var summary = string.Join('\n', renderedLines);
        if (summary.Length > safeMaxChars)
            return summary[..safeMaxChars].TrimEnd() + "…";

        return summary;
    }

    public static string FormatFileSize(long sizeBytes)
    {
        if (sizeBytes <= 0)
            return string.Empty;

        const double kb = 1024.0;
        const double mb = 1024.0 * 1024.0;
        const double gb = 1024.0 * 1024.0 * 1024.0;

        if (sizeBytes >= gb)
            return string.Create(CultureInfo.InvariantCulture, $"{sizeBytes / gb:0.00} GB");
        if (sizeBytes >= mb)
            return string.Create(CultureInfo.InvariantCulture, $"{sizeBytes / mb:0.0} MB");
        if (sizeBytes >= kb)
            return string.Create(CultureInfo.InvariantCulture, $"{sizeBytes / kb:0.0} KB");
        return string.Create(CultureInfo.InvariantCulture, $"{sizeBytes} B");
    }

    public static string FormatPublishedDate(DateTimeOffset? publishedAtUtc) =>
        publishedAtUtc is { } dt
            ? dt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : string.Empty;

    internal static IReadOnlyList<ReleaseNoteSpan> ParseInlineSpans(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return [];

        var text = NormalizeInlineSyntax(rawText);
        var spans = new List<ReleaseNoteSpan>();
        var buffer = new StringBuilder();
        var i = 0;

        void FlushPlain()
        {
            if (buffer.Length == 0)
                return;
            AppendSpan(spans, new ReleaseNoteSpan(buffer.ToString()));
            buffer.Clear();
        }

        while (i < text.Length)
        {
            if (text[i] == '`')
            {
                var close = text.IndexOf('`', i + 1);
                if (close > i + 1)
                {
                    FlushPlain();
                    var code = text[(i + 1)..close];
                    AppendSpan(spans, new ReleaseNoteSpan(code, IsCode: true));
                    i = close + 1;
                    continue;
                }
            }

            if (i + 1 < text.Length &&
                ((text[i] == '*' && text[i + 1] == '*') || (text[i] == '_' && text[i + 1] == '_')))
            {
                var delimiter = text.Substring(i, 2);
                var close = text.IndexOf(delimiter, i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    FlushPlain();
                    var inner = text[(i + 2)..close];
                    AppendSpan(spans, new ReleaseNoteSpan(inner, IsBold: true));
                    i = close + 2;
                    continue;
                }
            }

            buffer.Append(text[i]);
            i++;
        }

        FlushPlain();
        return spans;
    }

    private static bool IsCoveredByRecordedVersion(string? latestVersion, string? recordedVersion)
    {
        if (string.IsNullOrWhiteSpace(latestVersion) || string.IsNullOrWhiteSpace(recordedVersion))
            return false;

        if (AppUpdateService.TryParseSemVersion(recordedVersion, out _) &&
            AppUpdateService.TryParseSemVersion(latestVersion, out _))
        {
            return !AppUpdateService.IsNewerVersion(recordedVersion, latestVersion);
        }

        return string.Equals(
            NormalizeVersionTag(latestVersion),
            NormalizeVersionTag(recordedVersion),
            StringComparison.OrdinalIgnoreCase);
    }

    private static ReleaseNoteBlock? BuildCalloutBlock(List<string> quoteLines)
    {
        if (quoteLines.Count == 0)
            return null;

        var tone = ReleaseNoteCalloutTone.Info;
        var title = "说明";
        var startIndex = 0;

        var alertMatch = GitHubAlertRegex().Match(quoteLines[0]);
        if (alertMatch.Success)
        {
            var alertKind = alertMatch.Groups[1].Value.ToUpperInvariant();
            (tone, title) = alertKind switch
            {
                "TIP" => (ReleaseNoteCalloutTone.Tip, "提示"),
                "WARNING" => (ReleaseNoteCalloutTone.Warning, "升级提醒"),
                "CAUTION" => (ReleaseNoteCalloutTone.Warning, "重要警告"),
                "IMPORTANT" => (ReleaseNoteCalloutTone.Warning, "重要说明"),
                _ => (ReleaseNoteCalloutTone.Info, "说明"),
            };

            var remainder = alertMatch.Groups[2].Value.Trim();
            if (remainder.Length > 0)
                quoteLines[0] = remainder;
            else
                startIndex = 1;
        }

        var body = string.Join(" ", quoteLines.Skip(startIndex).Where(l => l.Length > 0)).Trim();
        if (body.Length == 0)
            return null;

        var spans = ParseInlineSpans(body);
        if (spans.Count == 0)
            return null;

        return new ReleaseNoteBlock(
            ReleaseNoteBlockKind.Callout,
            spans,
            CalloutTone: tone,
            CalloutTitle: title);
    }

    private static bool TryAddBlock(
        List<ReleaseNoteBlock> blocks,
        int maxBlocks,
        ReleaseNoteBlock block,
        ref bool truncated)
    {
        if (blocks.Count >= maxBlocks)
        {
            truncated = true;
            return false;
        }

        blocks.Add(block);
        return true;
    }

    private static string NormalizeRawMarkdown(string raw) =>
        raw.Replace("\r\n", "\n", StringComparison.Ordinal)
           .Replace('\r', '\n')
           .Trim();

    private static string NormalizeInlineSyntax(string rawText)
    {
        var text = BreakTagRegex().Replace(rawText, " ");
        text = MarkdownLinkRegex().Replace(text, "$1");
        text = StripSimpleHtmlTagsRegex().Replace(text, string.Empty);
        text = text
            .Replace("&amp;", "&", StringComparison.Ordinal)
            .Replace("&lt;", "<", StringComparison.Ordinal)
            .Replace("&gt;", ">", StringComparison.Ordinal)
            .Replace("&quot;", "\"", StringComparison.Ordinal);
        return text.Trim();
    }

    private static void AppendSpan(List<ReleaseNoteSpan> spans, ReleaseNoteSpan next)
    {
        if (string.IsNullOrEmpty(next.Text))
            return;

        if (spans.Count > 0)
        {
            var prev = spans[^1];
            if (prev.IsBold == next.IsBold && prev.IsCode == next.IsCode)
            {
                spans[^1] = prev with { Text = prev.Text + next.Text };
                return;
            }
        }

        spans.Add(next);
    }

    private static string StripTrailingHashes(string heading)
    {
        var result = heading.TrimEnd();
        while (result.EndsWith('#'))
            result = result[..^1].TrimEnd();
        return result;
    }

    private static bool IsAppendixHeading(string headingText)
    {
        var plain = string.Concat(ParseInlineSpans(headingText).Select(s => s.Text)).Trim();
        if (plain.Length == 0)
            return false;

        foreach (var keyword in AppendixHeadingKeywords)
        {
            if (plain.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool IsHorizontalRule(string trimmedLine) =>
        HorizontalRuleRegex().IsMatch(trimmedLine);

    private static bool IsBoilerplateLine(string trimmedLine) =>
        FullChangelogLineRegex().IsMatch(trimmedLine) ||
        Sha256LineRegex().IsMatch(trimmedLine);

    private static bool IsVerboseHashOrEmptyCodeBlock(List<string> lines)
    {
        var nonEmpty = lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (nonEmpty.Count == 0)
            return true;

        var hashCount = nonEmpty.Count(l => Sha256LineRegex().IsMatch(l));
        return hashCount > 0 && hashCount >= (nonEmpty.Count + 1) / 2;
    }

    private static string BuildFallbackPlainText(string normalized)
    {
        var stripped = HtmlCommentRegex().Replace(normalized, string.Empty);
        stripped = MarkdownLinkRegex().Replace(stripped, "$1");
        stripped = StripSimpleHtmlTagsRegex().Replace(stripped, string.Empty);
        stripped = MultiWhitespaceRegex().Replace(stripped, " ").Trim();
        if (stripped.Length <= MaxFallbackPlainTextLength)
            return stripped;

        return stripped[..MaxFallbackPlainTextLength].TrimEnd() + "…";
    }

    [GeneratedRegex(@"<!--[\s\S]*?-->", RegexOptions.Compiled)]
    private static partial Regex HtmlCommentRegex();

    [GeneratedRegex(@"<details\b[^>]*>[\s\S]*?</details>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DetailsBlockRegex();

    [GeneratedRegex(@"^(#{1,4})\s+(.+)$", RegexOptions.Compiled)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^\s*[-*+•]\s+(.+)$", RegexOptions.Compiled)]
    private static partial Regex UnorderedBulletRegex();

    [GeneratedRegex(@"^\s*(\d{1,3})[.)]\s+(.+)$", RegexOptions.Compiled)]
    private static partial Regex OrderedBulletRegex();

    [GeneratedRegex(@"^\[!(NOTE|TIP|IMPORTANT|WARNING|CAUTION)\]\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex GitHubAlertRegex();

    [GeneratedRegex(@"^([-*_])\s*\1\s*\1[\s\-*_]*$", RegexOptions.Compiled)]
    private static partial Regex HorizontalRuleRegex();

    [GeneratedRegex(@"^\*{0,2}Full\s+Changelog\*{0,2}\s*:\s*https?://\S+$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex FullChangelogLineRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}(\s+\*?\S.*)?$", RegexOptions.Compiled)]
    private static partial Regex Sha256LineRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\(https?://[^\s)]+\)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex BreakTagRegex();

    [GeneratedRegex(@"</?(?:p|div|span|strong|em|b|i|code|summary|ul|ol|li|a\b[^>]*)>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex StripSimpleHtmlTagsRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex MultiWhitespaceRegex();
}

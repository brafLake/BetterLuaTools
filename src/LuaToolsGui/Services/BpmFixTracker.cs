using System.Text.Json.Serialization;
using LuaToolsGui.Services.Downloads;

namespace LuaToolsGui.Services;

/// <summary>What the Steam pages are told about a fix being applied.</summary>
internal sealed record FixStatus(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("step")] string Step,
    [property: JsonPropertyName("stepStatus")] string StepStatus,
    [property: JsonPropertyName("percent")] double Percent,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("appid")] long AppId,
    [property: JsonPropertyName("fix")] string Fix,
    [property: JsonPropertyName("title")] string Title);

/// <summary>One fix being applied from Steam: up to two queue items, the pinned lua first and the game files
/// after it.</summary>
internal sealed class BpmFixTracker
{
    public long AppId;
    public string FixId = "";
    public string Title = "";
    public DownloadItem? ManifestItem;
    public DownloadItem? FixItem;
    // True when this fix also has the "fix" (files) slot: while FixItem is still null the apply is
    // between the manifest and the fix job (chained), so the status must stay "running".
    public bool ExpectsFix;
    // Set by CancelGameFix: the chained fix job must not be enqueued after a cancelled manifest.
    public volatile bool Cancelled;
    // Set when the chained fix job could not be enqueued after the manifest finished.
    public volatile bool ChainFailed;
    public string ChainMessage = "";
    public readonly object Gate = new();

    /// <summary>Work is running or about to: neither a second apply nor a revert may start.</summary>
    public bool IsActive
    {
        get
        {
            lock (Gate)
            {
                // Snapshot reads: IsActive reads the thread-safe snapshot, never torn property state.
                if (ManifestItem?.Snapshot.IsActive == true || FixItem?.Snapshot.IsActive == true) return true;
                if (Cancelled || ChainFailed || FixItem is not null) return false;
                // Registered but not queued yet, or between the manifest and the files.
                return ManifestItem is null || (ExpectsFix && ManifestItem.Snapshot.Status == DownloadStatus.Completed);
            }
        }
    }

    /// <summary>Snapshot of a BPM fix job derived from its DownloadQueue items (no callbacks needed, so a
    /// reused in-flight queue item — same DedupeKey — reports exactly like a freshly created one).</summary>
    public FixStatus Status()
    {
        lock (Gate)
        {
            var slots = new List<(string Slot, DownloadItem? Item)>();
            if (ManifestItem is not null) slots.Add(("manifest", ManifestItem));
            if (FixItem is not null) slots.Add(("fix", FixItem));

            bool anyActive = false, anyFailed = false, anyCancelled = false, anyCompleted = false;
            string step = "", stepStatus = "";
            double percent = 0;
            string failMsg = "", doneMsg = "", cancelMsg = "";
            foreach (var (slot, item) in slots)
            {
                if (item is null) continue;
                // Atomic snapshot: these items are mutated on the WPF dispatcher while this runs on an
                // HTTP thread (torn reads could yield percent > 100 or done-with-old-bytes).
                var snap = item.Snapshot;
                switch (snap.Status)
                {
                    case DownloadStatus.Completed:
                        anyCompleted = true;
                        if (!string.IsNullOrWhiteSpace(snap.Message)) doneMsg = snap.Message!;
                        break;
                    case DownloadStatus.Failed:
                        anyFailed = true;
                        if (!string.IsNullOrWhiteSpace(snap.Message)) failMsg = snap.Message!;
                        break;
                    case DownloadStatus.Cancelled:
                        anyCancelled = true;
                        if (!string.IsNullOrWhiteSpace(snap.Message)) cancelMsg = snap.Message!;
                        break;
                    default:
                        if (!anyActive)
                        {
                            step = slot;
                            stepStatus = snap.Status.ToString();
                            percent = snap.Percent;
                        }
                        anyActive = true;
                        break;
                }
            }

            // The manifest finished but the chained "fix" job was not enqueued yet: keep reporting
            // running so the UI does not finish the flow early. If the whole apply was cancelled in
            // that window, report cancelled (not "done" from the manifest alone). If chaining failed,
            // report the error instead of hanging in "running" forever.
            if (FixItem is null && ExpectsFix && !anyActive)
            {
                if (ChainFailed)
                {
                    anyFailed = true;
                    if (failMsg.Length == 0) failMsg = ChainMessage;
                }
                else if (Cancelled) { anyCancelled = true; if (cancelMsg.Length == 0) cancelMsg = Resources.Strings.Err_Cancelled; }
                else if (!anyFailed && !anyCancelled)
                {
                    anyActive = true;
                    if (step.Length == 0) { step = "fix"; stepStatus = "Queued"; percent = 0; }
                }
            }

            string status = anyActive ? "running" : anyFailed ? "error" : anyCancelled ? "cancelled" : anyCompleted ? "done" : "queued";
            bool ok = !anyActive && !anyFailed && !anyCancelled && anyCompleted;
            string message = status == "error" ? (failMsg.Length > 0 ? failMsg : doneMsg)
                : status == "cancelled" ? (cancelMsg.Length > 0 ? cancelMsg : failMsg)
                : status == "done" ? doneMsg : "";
            return new FixStatus(status, ok, step, stepStatus, Math.Round(percent, 1), message, AppId, FixId, Title);
        }
    }
}

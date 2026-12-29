using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PersonnelApp.Models;

namespace PersonnelApp.Services
{
    public sealed class AuditLogEntry
    {
        public string Timestamp { get; init; } = string.Empty;
        public string User { get; init; } = string.Empty;
        public string Action { get; init; } = string.Empty;
        public string Details { get; init; } = string.Empty;
        public string RawLine { get; init; } = string.Empty;
    }

    public sealed class WatchlistRow
    {
        public int RecordId { get; init; }
        public string FullName { get; init; } = string.Empty;
        public string PersonnelType { get; init; } = string.Empty;
        public string ProcessingType { get; init; } = string.Empty;
        public string Role { get; init; } = string.Empty;
        public string Supervisor { get; init; } = string.Empty;
        public string Completion { get; init; } = string.Empty;
        public int StalledDays { get; init; }
        public bool IsStalled { get; init; }
        public string ExpirationStatus { get; init; } = string.Empty;
        public string WatchlistReason { get; init; } = string.Empty;
    }

    public sealed class ReportingAndAuditService
    {
        public bool IsRecordStalled(PersonnelRecord? record, int thresholdDays = 14)
        {
            if (record == null || record.IsArchived) return false;

            string rawCompletion = (record.Completion ?? string.Empty).Replace("%", "").Trim();
            if (double.TryParse(rawCompletion, out double pct) && pct >= 100)
            {
                return false;
            }

            // Use DateSaved if available (tracks last touch/save); otherwise fall back to StartDate
            DateTime anchorDate = DateTime.MinValue;
            if (!string.IsNullOrWhiteSpace(record.DateSaved) && DateTime.TryParse(record.DateSaved, out DateTime saved))
            {
                anchorDate = saved;
            }
            else if (!string.IsNullOrWhiteSpace(record.StartDate) && DateTime.TryParse(record.StartDate, out DateTime started))
            {
                anchorDate = started;
            }

            if (anchorDate == DateTime.MinValue) return false;

            return (DateTime.Now.Date - anchorDate.Date).TotalDays >= thresholdDays;
        }

        public int GetStalledDays(PersonnelRecord? record)
        {
            if (record == null) return 0;

            if (!string.IsNullOrWhiteSpace(record.DateSaved) && DateTime.TryParse(record.DateSaved, out DateTime saved))
            {
                return Math.Max(0, (int)(DateTime.Now.Date - saved.Date).TotalDays);
            }

            if (!string.IsNullOrWhiteSpace(record.StartDate) && DateTime.TryParse(record.StartDate, out DateTime started))
            {
                return Math.Max(0, (int)(DateTime.Now.Date - started.Date).TotalDays);
            }

            return 0;
        }

        public List<AuditLogEntry> LoadAuditEntries(string? logFilePath)
        {
            var entries = new List<AuditLogEntry>();
            if (string.IsNullOrWhiteSpace(logFilePath) || !File.Exists(logFilePath))
            {
                return entries;
            }

            foreach (string line in File.ReadAllLines(logFilePath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;

                // Expected format from AdminAuditService: "2026-12-02 10:15:00 | User | ACTION | Details"
                var parts = line.Split('|', 4);
                if (parts.Length >= 4)
                {
                    entries.Add(new AuditLogEntry
                    {
                        Timestamp = parts[0].Trim(),
                        User = parts[1].Trim(),
                        Action = parts[2].Trim(),
                        Details = parts[3].Trim(),
                        RawLine = line
                    });
                }
                else
                {
                    entries.Add(new AuditLogEntry
                    {
                        Timestamp = string.Empty,
                        User = string.Empty,
                        Action = "LOG",
                        Details = line.Trim(),
                        RawLine = line
                    });
                }
            }

            entries.Reverse(); // Newest entries first
            return entries;
        }

        public string GetStalledBadgeText(PersonnelRecord? record, int thresholdDays = 14)
        {
            if (record == null || record.IsArchived)
                return string.Empty;

            string rawCompletion = (record.Completion ?? string.Empty).Replace("%", "").Trim();
            if (double.TryParse(rawCompletion, out double pct) && pct >= 100)
                return "Complete";

            int days = GetStalledDays(record);
            if (days <= 0)
                return "Today";

            return days >= thresholdDays ? $"{days}d (Stalled)" : $"{days}d";
        }

        public List<WatchlistRow> BuildStalledAndExpiringWatchlist(
            IEnumerable<PersonnelRecord>? records,
            Func<PersonnelRecord, (bool IsSubContractor, int DaysRemaining, bool NeedsRenewal)> expirationChecker,
            int stalledThresholdDays = 14)
        {
            var rows = new List<WatchlistRow>();
            if (records == null) return rows;

            foreach (var r in records)
            {
                if (r == null || r.IsArchived) continue;

                bool isStalled = IsRecordStalled(r, stalledThresholdDays);
                int stalledDays = GetStalledDays(r);

                var ctr = expirationChecker(r);
                bool isExpiring = ctr.IsSubContractor && (ctr.DaysRemaining < 0 || ctr.NeedsRenewal);

                if (!isStalled && !isExpiring) continue;

                var reasons = new List<string>();
                if (isStalled) reasons.Add($"Stalled ({stalledDays}d)");
                if (isExpiring)
                {
                    reasons.Add(ctr.DaysRemaining < 0
                        ? $"CTR Expired ({Math.Abs(ctr.DaysRemaining)}d ago)"
                        : $"CTR Renewal ({ctr.DaysRemaining}d left)");
                }

                string expStatus = ctr.IsSubContractor
                    ? (ctr.DaysRemaining < 0 ? $"Expired ({Math.Abs(ctr.DaysRemaining)}d)" : $"{ctr.DaysRemaining}d left")
                    : "N/A";

                rows.Add(new WatchlistRow
                {
                    RecordId = r.RecordID,
                    FullName = string.IsNullOrWhiteSpace(r.FullName) ? "(Unnamed)" : r.FullName.Trim(),
                    PersonnelType = r.PersonnelType ?? string.Empty,
                    ProcessingType = r.ProcessingType ?? string.Empty,
                    Role = r.Role ?? string.Empty,
                    Supervisor = r.Supervisor ?? string.Empty,
                    Completion = r.Completion ?? "0%",
                    StalledDays = stalledDays,
                    IsStalled = isStalled,
                    ExpirationStatus = expStatus,
                    WatchlistReason = string.Join(" + ", reasons)
                });
            }

            return rows
                .OrderByDescending(x => x.StalledDays)
                .ThenBy(x => x.FullName)
                .ToList();
        }

        public string FormatWatchlistDigest(IEnumerable<WatchlistRow> rows)
        {
            var list = rows.ToList();
            var sb = new StringBuilder();
            sb.AppendLine($"Stalled (>14d) & Expiring Watchlist — {DateTime.Now:yyyy-MM-dd}");
            sb.AppendLine("=========================================================");

            foreach (var item in list)
            {
                sb.AppendLine(
                    $"• #{item.RecordId} {item.FullName} | Role: {(string.IsNullOrWhiteSpace(item.Role) ? "N/A" : item.Role)} | " +
                    $"Type: {item.ProcessingType} | Progress: {item.Completion} | {item.WatchlistReason} | Sup: {(string.IsNullOrWhiteSpace(item.Supervisor) ? "N/A" : item.Supervisor)}");
            }

            return sb.ToString();
        }

        public void ExportWatchlistCsv(string filePath, IEnumerable<WatchlistRow> rows)
        {
            static string CsvEscape(string? val)
            {
                string s = val ?? string.Empty;
                if (s.Contains('"') || s.Contains(',') || s.Contains('\n') || s.Contains('\r'))
                {
                    return $"\"{s.Replace("\"", "\"\"")}\"";
                }
                return s;
            }

            var sb = new StringBuilder();
            sb.AppendLine("RecordID,FullName,PersonnelType,ProcessingType,Role,Supervisor,Completion,StalledDays,ExpirationStatus,WatchlistReason");

            foreach (var r in rows)
            {
                sb.AppendLine(string.Join(",",
                    r.RecordId,
                    CsvEscape(r.FullName),
                    CsvEscape(r.PersonnelType),
                    CsvEscape(r.ProcessingType),
                    CsvEscape(r.Role),
                    CsvEscape(r.Supervisor),
                    CsvEscape(r.Completion),
                    r.StalledDays,
                    CsvEscape(r.ExpirationStatus),
                    CsvEscape(r.WatchlistReason)));
            }

            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
        }
    }
}
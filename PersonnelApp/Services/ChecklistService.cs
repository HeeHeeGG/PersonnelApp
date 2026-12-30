using System;
using System.Collections.Generic;
using System.Linq;
using PersonnelApp.Models;

namespace PersonnelApp.Services
{
    public class ChecklistService
    {
        private const string ClearedTabPrefix = "__CLEARED_TAB__:";

        private const string RenameSeparator = "=>";

        private static string GetClearedTabToken(int checklistIndex) => $"{ClearedTabPrefix}{checklistIndex}";

        private static bool IsTabMarkedCleared(PersonnelRecord? record, int checklistIndex)
        {
            if (record?.RemovedChecklistTasks == null) return false;
            string token = GetClearedTabToken(checklistIndex);
            return record.RemovedChecklistTasks.Any(r => string.Equals(r, token, StringComparison.OrdinalIgnoreCase));
        }

        private static void SetTabCleared(PersonnelRecord record, int checklistIndex, bool cleared)
        {
            record.RemovedChecklistTasks ??= new List<string>();
            string token = GetClearedTabToken(checklistIndex);
            record.RemovedChecklistTasks.RemoveAll(r => string.Equals(r, token, StringComparison.OrdinalIgnoreCase));
            if (cleared)
            {
                record.RemovedChecklistTasks.Add(token);
            }
        }

        public List<string> GetEffectiveTasks(
            PersonnelRecord? record,
            int checklistIndex,
            string role,
            string processingType,
            bool includeRenewalTicket = false)
        {
            bool isOut = string.Equals(processingType, "Out-Processing", StringComparison.OrdinalIgnoreCase);

            List<string> baseTasks = checklistIndex switch
            {
                0 => GetNiprBaseline(isOut),
                1 => GetCompanyBaseline(isOut, includeRenewalTicket),
                _ => GetRoleBaseline(role, isOut)
            };

            List<string> customTasks = record == null
                ? new List<string>()
                : GetCustomTaskList(record, checklistIndex) ?? new List<string>();

            bool tabCleared = IsTabMarkedCleared(record, checklistIndex);

            IEnumerable<string> sourceSequence;
            if (customTasks.Count > 0)
            {
                sourceSequence = tabCleared ? customTasks : customTasks.Concat(baseTasks);
            }
            else
            {
                sourceSequence = tabCleared ? Enumerable.Empty<string>() : baseTasks;
            }

            var combined = new List<string>();
            foreach (var task in sourceSequence)
            {
                if (!string.IsNullOrWhiteSpace(task) &&
                    !combined.Any(existing => string.Equals(existing, task, StringComparison.OrdinalIgnoreCase)))
                {
                    combined.Add(task);
                }
            }

            if (record == null)
                return combined;

            record.RemovedChecklistTasks ??= new List<string>();
            record.RenamedChecklistTasks ??= new List<string>();

            var renameMap = ParseRenameMap(record.RenamedChecklistTasks);

            var result = new List<string>();
            foreach (var task in combined)
            {
                string effectiveName = renameMap.TryGetValue(task, out string? renamed) && !string.IsNullOrWhiteSpace(renamed)
                    ? renamed
                    : task;

                bool isRemoved = record.RemovedChecklistTasks.Any(r =>
                    !r.StartsWith(ClearedTabPrefix, StringComparison.OrdinalIgnoreCase) &&
                    (string.Equals(r, task, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(r, effectiveName, StringComparison.OrdinalIgnoreCase)));

                if (!isRemoved && !result.Any(x => string.Equals(x, effectiveName, StringComparison.OrdinalIgnoreCase)))
                {
                    result.Add(effectiveName);
                }
            }

            return result;
        }

        public void AddTask(PersonnelRecord record, int checklistIndex, string taskName)
        {
            if (record == null || string.IsNullOrWhiteSpace(taskName))
                return;

            string cleanName = taskName.Trim();
            record.RemovedChecklistTasks ??= new List<string>();
            record.RenamedChecklistTasks ??= new List<string>();

            SetTabCleared(record, checklistIndex, false);
            record.RemovedChecklistTasks.RemoveAll(r => string.Equals(r, cleanName, StringComparison.OrdinalIgnoreCase));

            var customList = GetCustomTaskList(record, checklistIndex);
            if (!customList.Any(t => string.Equals(t, cleanName, StringComparison.OrdinalIgnoreCase)))
            {
                customList.Add(cleanName);
            }
        }

        public void RemoveTasks(
            PersonnelRecord record,
            int checklistIndex,
            string role,
            string processingType,
            bool includeRenewalTicket,
            IEnumerable<string> tasksToRemove)
        {
            if (record == null || tasksToRemove == null)
                return;

            record.RemovedChecklistTasks ??= new List<string>();
            record.RenamedChecklistTasks ??= new List<string>();

            var existingTasks = GetEffectiveTasks(record, checklistIndex, role, processingType, includeRenewalTicket);
            var customList = GetCustomTaskList(record, checklistIndex);
            var renameMap = ParseRenameMap(record.RenamedChecklistTasks);

            var removedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var rawTask in tasksToRemove)
            {
                if (string.IsNullOrWhiteSpace(rawTask))
                    continue;

                string target = rawTask.Trim();
                removedSet.Add(target);

                customList.RemoveAll(t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase));

                var matchingKeys = renameMap
                    .Where(kvp => string.Equals(kvp.Value, target, StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(kvp.Key, target, StringComparison.OrdinalIgnoreCase))
                    .Select(kvp => kvp.Key)
                    .ToList();

                foreach (var key in matchingKeys)
                {
                    if (!record.RemovedChecklistTasks.Any(r => string.Equals(r, key, StringComparison.OrdinalIgnoreCase)))
                    {
                        record.RemovedChecklistTasks.Add(key);
                    }
                    renameMap.Remove(key);
                }

                if (!record.RemovedChecklistTasks.Any(r => string.Equals(r, target, StringComparison.OrdinalIgnoreCase)))
                {
                    record.RemovedChecklistTasks.Add(target);
                }

                record.CompletedTasks?.RemoveAll(t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase));
                record.InProcessingCompletedTasks?.RemoveAll(t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase));
                record.OutProcessingCompletedTasks?.RemoveAll(t => string.Equals(t, target, StringComparison.OrdinalIgnoreCase));
            }

            if (existingTasks.Count > 0 && existingTasks.All(t => removedSet.Contains(t)))
            {
                SetTabCleared(record, checklistIndex, true);
            }

            record.RenamedChecklistTasks = renameMap
                .Where(kvp => !string.IsNullOrWhiteSpace(kvp.Key) && !string.IsNullOrWhiteSpace(kvp.Value))
                .Select(kvp => $"{kvp.Key}{RenameSeparator}{kvp.Value}")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public void ResetChecklistToDefault(
            PersonnelRecord? record,
            int checklistIndex,
            string role,
            string processingType,
            bool includeRenewalTicket = false)
        {
            if (record == null) return;

            var customList = GetCustomTaskList(record, checklistIndex);
            customList.Clear();
            SetTabCleared(record, checklistIndex, false);

            bool isOut = string.Equals(processingType, "Out-Processing", StringComparison.OrdinalIgnoreCase);
            List<string> baseTasks = checklistIndex switch
            {
                0 => GetNiprBaseline(isOut),
                1 => GetCompanyBaseline(isOut, includeRenewalTicket),
                _ => GetRoleBaseline(role, isOut)
            };

            if (record.RemovedChecklistTasks != null && record.RemovedChecklistTasks.Count > 0)
            {
                record.RemovedChecklistTasks.RemoveAll(removed =>
                    baseTasks.Any(b => string.Equals(b, removed, StringComparison.OrdinalIgnoreCase)));
            }

            if (record.RenamedChecklistTasks != null && record.RenamedChecklistTasks.Count > 0)
            {
                record.RenamedChecklistTasks.RemoveAll(entry =>
                {
                    int sepIdx = entry.IndexOf("=>", StringComparison.Ordinal);
                    string original = sepIdx >= 0 ? entry[..sepIdx].Trim() : entry.Trim();
                    return baseTasks.Any(b => string.Equals(b, original, StringComparison.OrdinalIgnoreCase));
                });
            }
        }

        public void RenameTask(
            PersonnelRecord record,
            int checklistIndex,
            string role,
            string processingType,
            bool includeRenewalTicket,
            string oldName,
            string newName)
        {
            if (record == null || string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName))
                return;

            string cleanOld = oldName.Trim();
            string cleanNew = newName.Trim();

            if (string.Equals(cleanOld, cleanNew, StringComparison.Ordinal))
                return;

            record.RenamedChecklistTasks ??= new List<string>();
            record.RemovedChecklistTasks ??= new List<string>();

            // 1. Update in custom list if present
            var customList = GetCustomTaskList(record, checklistIndex);
            int customIdx = customList.FindIndex(t => string.Equals(t, cleanOld, StringComparison.OrdinalIgnoreCase));
            if (customIdx >= 0)
            {
                customList[customIdx] = cleanNew;
            }
            else
            {
                // 2. Otherwise track per-record rename mapping (preserving original baseline key if chained)
                var renameMap = ParseRenameMap(record.RenamedChecklistTasks);
                string originalKey = cleanOld;

                foreach (var kvp in renameMap)
                {
                    if (string.Equals(kvp.Value, cleanOld, StringComparison.OrdinalIgnoreCase))
                    {
                        originalKey = kvp.Key;
                        break;
                    }
                }

                renameMap[originalKey] = cleanNew;
                record.RenamedChecklistTasks = renameMap
                    .Select(kvp => $"{kvp.Key}{RenameSeparator}{kvp.Value}")
                    .ToList();
            }

            // 3. Migrate checked/completed status to the new task label
            MoveCompletedStatus(record, cleanOld, cleanNew);

            // 4. Rebind task attachment to the new task label
            if (record.TaskAttachments != null && record.TaskAttachments.TryGetValue(cleanOld, out string? attachmentPath))
            {
                record.TaskAttachments.Remove(cleanOld);
                record.TaskAttachments[cleanNew] = attachmentPath;
            }
        }

        public void ApplyTaskOrder(
            PersonnelRecord? record,
            int checklistIndex,
            string role,
            string processingType,
            bool includeRenewalTicket,
            IList<string> orderedTasks)
        {
            if (record == null || orderedTasks == null || orderedTasks.Count == 0) return;

            var cleaned = orderedTasks
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (cleaned.Count == 0) return;

            var customList = GetCustomTaskList(record, checklistIndex);
            customList.Clear();
            customList.AddRange(cleaned);
        }

        private static Dictionary<string, string> ParseRenameMap(IEnumerable<string> entries)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (entries == null) return map;

            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry)) continue;
                int sepIndex = entry.IndexOf(RenameSeparator, StringComparison.Ordinal);
                if (sepIndex <= 0) continue;

                string oldName = entry.Substring(0, sepIndex).Trim();
                string newName = entry.Substring(sepIndex + RenameSeparator.Length).Trim();

                if (!string.IsNullOrWhiteSpace(oldName) && !string.IsNullOrWhiteSpace(newName))
                {
                    map[oldName] = newName;
                }
            }

            return map;
        }

        private static void MoveCompletedStatus(PersonnelRecord record, string oldName, string newName)
        {
            var lists = new[]
            {
                record.CompletedTasks,
                record.InProcessingCompletedTasks,
                record.OutProcessingCompletedTasks
            };

            foreach (var list in lists)
            {
                if (list == null) continue;
                int removed = list.RemoveAll(t => string.Equals(t, oldName, StringComparison.OrdinalIgnoreCase));
                if (removed > 0 && !list.Any(t => string.Equals(t, newName, StringComparison.OrdinalIgnoreCase)))
                {
                    list.Add(newName);
                }
            }
        }

        private static List<string> GetCustomTaskList(PersonnelRecord record, int checklistIndex)
        {
            return checklistIndex switch
            {
                0 => record.CustomNiprTasks ??= new List<string>(),
                1 => record.CustomCompanyTasks ??= new List<string>(),
                _ => record.CustomRoleTasks ??= new List<string>()
            };
        }

        public void ApplyTaskOrderToAllRecords(
            IEnumerable<PersonnelRecord> allRecords,
            int checklistIndex,
            IList<string> orderedTemplateTasks,
            Func<PersonnelRecord, bool>? shouldIncludeRenewal = null)
        {
            if (allRecords == null || orderedTemplateTasks == null || orderedTemplateTasks.Count == 0) return;

            var templateOrder = orderedTemplateTasks
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (templateOrder.Count == 0) return;

            foreach (var rec in allRecords)
            {
                if (rec == null) continue;

                bool includeRenewal = shouldIncludeRenewal?.Invoke(rec) ?? false;

                var currentRecordTasks = GetEffectiveTasks(
                    rec,
                    checklistIndex,
                    rec.Role ?? string.Empty,
                    rec.ProcessingType ?? "In-Processing",
                    includeRenewal
                );

                var reordered = currentRecordTasks
                    .Select((task, originalIdx) => new
                    {
                        Task = task,
                        TemplateIdx = templateOrder.FindIndex(t => string.Equals(t, task, StringComparison.OrdinalIgnoreCase)),
                        OriginalIdx = originalIdx
                    })
                    .OrderBy(x => x.TemplateIdx >= 0 ? 0 : 1)
                    .ThenBy(x => x.TemplateIdx >= 0 ? x.TemplateIdx : x.OriginalIdx)
                    .Select(x => x.Task)
                    .ToList();

                if (reordered.Count > 0)
                {
                    var customList = GetCustomTaskList(rec, checklistIndex);
                    customList.Clear();
                    customList.AddRange(reordered);
                }
            }
        }

        private static List<string> GetNiprBaseline(bool isOut) => isOut
            /// NIPR Checklist
            ? new List<string>
            {
                "Disable/Deprovision NIPR Account",
                "Contractor CAC Retrieval Form ONLY Section 1 Filled Out & sent to Security Manager",
                "GPMS Receipt Signed via Digital Signature by Owner",
                "Signed GPMS Receipt Stamped by MPF",
                "Signed & Stamped GPMS Receipt Sent to Security Manager",
                "CAC Returned to MPF",
                "SOFA Card Stamped & Returned to MPF",
                "Equipment Return (E.g. Computer)",
                "Security Briefing (Out-Processing)"
            }
            : new List<string>
            {
                "NIPR 2875",
                "AF Rules of Behavior",
                "DOD Info System User Agreement",
                "Cyber Awareness Training",
                "NIPR Account Provisioned"
            };

        private static List<string> GetCompanyBaseline(bool isOut, bool includeRenewalTicket)
        {   //// Company Checklist /////
            var tasks = isOut
                ? new List<string>
                {
                    "Base Access & Vehicle Pass Returned",
                    "CAC or DBIDS Returned",
                    "SOFA Card Returned",
                    "Notified HR to Terminate LOA",
                    "Equipment Return (E.g. Computer)",
                    "Section 1 of Contractor CAC Retrieval Form Filled",
                    "GPMS 4015-8 Receipt Acknowledgment E-Signed (by individual via CAC), signed by MPF office, and Sent to Security Manager",
                    "SNOW Ticket Request for Account/Email Termination",
                    "Site Manager Verification (Additonal Duties)"
                }
                : new List<string>
                {
                    "HRIS (SPOT LOA)",
                    "Email Account Created",
                    "Added to Recall roster",
                    "Base Access Badge",
                    "Vehicle Access Pass",
                    "Company Orientation",
                    "IT / Security",
                    "MP ICAM",
                    "DEERS 1172",
                    "DEERS Appointment",
                    "CAC Acquired",
                    "SOFA Acquired",
                    "IDP",
                    "Costpoint / Workday setup",
                    "Final Supervisor Sign off"
                };

            if (!isOut && includeRenewalTicket && !tasks.Contains("Submit 6-Month Account Renewal SNOW Ticket"))
            {
                tasks.Add("Submit 6-Month Account Renewal SNOW Ticket");
            }

            return tasks;
        }

        private static List<string> GetRoleBaseline(string role, bool isOut)
        {
            if (string.IsNullOrWhiteSpace(role))
            {
                return new List<string>
                {
                    isOut ? "General Role Offboarding" : "General Role Orientation",
                    isOut ? "Equipment Handover" : "Position Briefing"
                };
            }

            var roleRules = new Dictionary<string, (string[] InTasks, string[] OutTasks)>
            {
                ["it"] = (
                    new[] { "Privileged Access Agreement", "Admin Security Training", "Server Room Access" },
                    new[] { "Revoke Privileged Access", "Admin Offboarding Handover", "Server Room Access Revoked" }
                ),
                ["supply"] = (
                    new[] { "ELMS 2875", "Supply Initial Orientation" },
                    new[] { "Turn in Supply Gear", "Supply Handover Sheet" }
                ),
                ["supplies"] = (
                    new[] { "ELMS 2875", "Supply Initial Orientation" },
                    new[] { "Turn in Supply Gear", "Supply Handover Sheet" }
                ),
                ["tmo"] = (
                    new[] { "ELMS 2875", "CMOS", "ILSS", "Augistics", "ETA", "IGC", "WPM", "JCM" },
                    new[] { "ELMS Termination", "ILSS Termination", "Augistics Termination", "ETA Termination", "IGC Termination" }
                ),
                ["fuels"] = (
                    new[] { "ELMS 2875", "Form Completed" },
                    new[] { "ELMS Termination", "Form Return" }
                ),
                ["force protection"] = (
                    new[] { "ELMS 2875", "Form Completed" },
                    new[] { "ELMS Termination", "Form Return" }
                )
            };

            var tasks = new List<string>();
            bool matchedAny = false;

            foreach (var rule in roleRules)
            {
                if (role.Contains(rule.Key, StringComparison.OrdinalIgnoreCase))
                {
                    matchedAny = true;
                    foreach (var task in (isOut ? rule.Value.OutTasks : rule.Value.InTasks))
                    {
                        if (!tasks.Contains(task)) tasks.Add(task);
                    }
                }
            }

            if (!matchedAny)
            {
                tasks.Add($"{role} {(isOut ? "Outboarding Clearance" : "Position Orientation")}");
                tasks.Add($"{role} {(isOut ? "Equipment Return Checklist" : "Safety Checklist")}");
                tasks.Add($"{role} {(isOut ? "Final Role Sign-off" : "Equipment Sign-off")}");
            }

            return tasks;
        }
    }
}
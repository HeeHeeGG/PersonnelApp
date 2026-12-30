using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using PersonnelApp.Models;

namespace PersonnelApp.Services
{
    public class PersonnelService
    {
        private readonly string _csvPath;
        private readonly string _xmlConfigPath = Path.Combine(AppContext.BaseDirectory, "config.xml");

        // 1. Default constructor (used when the app starts normally)
        public PersonnelService()
        {
            string defaultDataDir = Path.Combine(AppContext.BaseDirectory, "Data");
            _csvPath = Path.Combine(defaultDataDir, "PersonnelData.csv");
        }

        // 2. Custom path constructor (used when switching via File > Open / New / Save As)
        public PersonnelService(string customPath)
        {
            if (string.IsNullOrWhiteSpace(customPath))
                throw new ArgumentException("CSV path cannot be empty.", nameof(customPath));

            _csvPath = customPath.Trim();
        }

        public List<PersonnelRecord> LoadRecords()
        {
            var records = new List<PersonnelRecord>();
            if (!File.Exists(_csvPath)) return records;

            string text = File.ReadAllText(_csvPath);
            int headerEnd = text.IndexOf('\n');
            string headerLine = headerEnd < 0 ? text : text.Substring(0, headerEnd);
            char delimiter = headerLine.Contains(';') ? ';' : ',';

            // A quoted field (e.g. multi-line Notes) may span several physical lines
            var rows = ReadCsvRows(text, delimiter);
            if (rows.Count <= 1) return records;

            var headers = rows[0].Select(h => h.Trim()).ToList();

            int GetIndex(string name) => headers.FindIndex(h => h.Equals(name, StringComparison.OrdinalIgnoreCase));

            int idxRecordID = GetIndex("RecordID");
            int idxFirstName = GetIndex("FirstName");
            int idxLastName = GetIndex("LastName");
            int idxPersonnelType = GetIndex("PersonnelType");
            int idxProcessingType = GetIndex("ProcessingType");
            int idxStartDate = GetIndex("StartDate");
            int idxEndDate = GetIndex("EndDate");
            int idxRole = GetIndex("Role");
            int idxDODID = GetIndex("DODID");
            int idxEmail = GetIndex("Email");
            int idxPhone = GetIndex("Phone");
            int idxSupervisor = GetIndex("Supervisor");
            int idxNotes = GetIndex("Notes");
            int idxAttachmentFolder = GetIndex("AttachmentFolder");
            int idxDateSaved = GetIndex("DateSaved");
            int idxInCompleted = GetIndex("InProcessingCompletedTasks");
            int idxOutCompleted = GetIndex("OutProcessingCompletedTasks");
            int idxCustomNipr = GetIndex("CustomNiprTasks");
            int idxCustomCompany = GetIndex("CustomCompanyTasks");
            int idxCustomRole = GetIndex("CustomRoleTasks");
            int idxStatusNotes = GetIndex("StatusNotes");
            int idxIsArchived = GetIndex("IsArchived");
            int idxRemovedTasks = GetIndex("RemovedChecklistTasks");
            int idxRenamedTasks = GetIndex("RenamedChecklistTasks");
            int idxCompletion = GetIndex("Completion");
            int idxAttachments = GetIndex("TaskAttachments");

            for (int i = 1; i < rows.Count; i++)
            {
                var parts = rows[i];
                string GetVal(int idx) => (idx >= 0 && idx < parts.Count) ? parts[idx].Trim() : string.Empty;

                if (int.TryParse(GetVal(idxRecordID), out int recordId))
                {
                    List<string> ParseList(string val) => string.IsNullOrEmpty(val) ? new List<string>() : val.Split(';').Select(t => t.Trim()).Where(t => !string.IsNullOrEmpty(t)).Distinct().ToList();

                    int idxCompletedLegacy = GetIndex("CompletedTasks");
                    var legacyCompleted = ParseList(GetVal(idxCompletedLegacy));
                    
                    var inTasks = ParseList(GetVal(idxInCompleted));
                    var outTasks = ParseList(GetVal(idxOutCompleted));

                    if (inTasks.Count == 0 && outTasks.Count == 0 && legacyCompleted.Count > 0)
                    {
                        inTasks = legacyCompleted;
                    }

                    bool.TryParse(GetVal(idxIsArchived), out bool isArchived);

                    records.Add(new PersonnelRecord
                    {
                        RecordID = recordId,
                        FirstName = GetVal(idxFirstName),
                        LastName = GetVal(idxLastName),
                        PersonnelType = GetVal(idxPersonnelType),
                        ProcessingType = GetVal(idxProcessingType),
                        StartDate = GetVal(idxStartDate),
                        //EndDate = GetVal(idxEndDate),
                        //Role = GetVal(idxRole),
                        DODID = GetVal(idxDODID),
                        Email = GetVal(idxEmail),
                        Phone = GetVal(idxPhone),
                        Supervisor = GetVal(idxSupervisor),
                        Notes = GetVal(idxNotes),
                        AttachmentFolder = GetVal(idxAttachmentFolder),
                        DateSaved = GetVal(idxDateSaved),
                        Completion = string.IsNullOrEmpty(GetVal(idxCompletion)) ? "0%" : GetVal(idxCompletion),
                        TaskAttachments = ParseAttachments(GetVal(idxAttachments)),
                        InProcessingCompletedTasks = inTasks,
                        OutProcessingCompletedTasks = outTasks,
                        CustomNiprTasks = ParseList(GetVal(idxCustomNipr)),
                        CustomCompanyTasks = ParseList(GetVal(idxCustomCompany)),
                        CustomRoleTasks = ParseList(GetVal(idxCustomRole)),
                        StatusNotes = GetVal(idxStatusNotes),
                        IsArchived = isArchived,
                        RemovedChecklistTasks = ParseList(GetVal(idxRemovedTasks)),
                        RenamedChecklistTasks = ParseList(GetVal(idxRenamedTasks)),

                        EndDate = idxEndDate >= 0 ? GetVal(idxEndDate) : string.Empty,

                        Role = GetVal(idxRole),
                    });
                }
            }
            return records;
        }


        private string GetResolvedConfigPath()
        {
            if (!string.IsNullOrWhiteSpace(_csvPath))
            {
                string? dbDir = Path.GetDirectoryName(Path.GetFullPath(_csvPath));
                if (!string.IsNullOrWhiteSpace(dbDir))
                {
                    string dbConfigPath = Path.Combine(dbDir, "config.xml");
                    if (File.Exists(dbConfigPath))
                    {
                        return dbConfigPath;
                    }
                }
            }

            return _xmlConfigPath;
        }

        public Dictionary<string, string> LoadPortalConfig()
        {
            var config = new Dictionary<string, string>();
            string configPath = GetResolvedConfigPath();
            if (!File.Exists(configPath)) return config;

            try
            {
                var doc = XDocument.Load(configPath);
                foreach (var element in doc.Descendants("Setting"))
                {
                    var key = element.Attribute("Key")?.Value;
                    var val = element.Attribute("Value")?.Value;
                    if (key != null && val != null) config[key] = val;
                }
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Could not load config.xml: {ex.Message}", "Error", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }

            return config;
        }

        public string CurrentCsvPath => _csvPath;

        private void CreateRollingBackup(int maxBackupsToKeep = 10)
        {
            if (string.IsNullOrWhiteSpace(_csvPath) || !File.Exists(_csvPath))
                return;

            string? directory = Path.GetDirectoryName(_csvPath);
            if (string.IsNullOrEmpty(directory)) return;

            string backupDir = Path.Combine(directory, "Backups");
            Directory.CreateDirectory(backupDir);

            string baseName = Path.GetFileNameWithoutExtension(_csvPath);
            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string backupFile = Path.Combine(backupDir, $"{baseName}_{timestamp}.csv");

            File.Copy(_csvPath, backupFile, overwrite: true);

            var backups = Directory.GetFiles(backupDir, $"{baseName}_*.csv")
                .OrderByDescending(f => File.GetCreationTimeUtc(f))
                .Skip(maxBackupsToKeep);

            foreach (var oldBackup in backups)
            {
                try { File.Delete(oldBackup); } catch { /* Ignore locked or in-use files */ }
            }
        }


        private static string EscapeCsvField(string? value)
        {
            string val = value ?? string.Empty;
            if (val.Contains('"'))
            {
                val = val.Replace("\"", "\"\"");
            }
            if (val.Contains(',') || val.Contains(';') || val.Contains('"') || val.Contains('\n') || val.Contains('\r'))
            {
                return $"\"{val}\"";
            }
            return val;
        }

        private static List<List<string>> ReadCsvRows(string text, char delimiter)
        {
            var rows = new List<List<string>>();
            var fields = new List<string>();
            var current = new System.Text.StringBuilder();
            bool inQuotes = false;

            void EndRow()
            {
                fields.Add(current.ToString());
                current.Clear();
                if (fields.Any(f => !string.IsNullOrWhiteSpace(f))) rows.Add(fields);
                fields = new List<string>();
            }

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuotes)
                {
                    if (c != '"') current.Append(c);
                    else if (i + 1 < text.Length && text[i + 1] == '"') { current.Append('"'); i++; }
                    else inQuotes = false;
                }
                else if (c == '"' && current.Length == 0) inQuotes = true;
                else if (c == delimiter) { fields.Add(current.ToString()); current.Clear(); }
                else if (c == '\n') EndRow();
                else if (c != '\r') current.Append(c);
            }

            if (current.Length > 0 || fields.Count > 0) EndRow();
            return rows;
        }

        private static Dictionary<string, string> ParseAttachments(string raw)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return dict;

            foreach (var pair in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int idx = pair.IndexOf("=>", StringComparison.Ordinal);
                if (idx <= 0) continue;

                string key = pair.Substring(0, idx).Trim();
                string path = pair.Substring(idx + 2).Trim();
                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(path))
                {
                    dict[key] = path;
                }
            }
            return dict;
        }

        private static string SerializeAttachments(Dictionary<string, string>? attachments)
        {
            if (attachments == null || attachments.Count == 0) return string.Empty;
            return string.Join(";", attachments
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                .Select(kv => $"{kv.Key}=>{kv.Value}"));
        }


        public void SaveRecords(List<PersonnelRecord> records)
        {
            if (string.IsNullOrWhiteSpace(_csvPath))
                throw new InvalidOperationException("No CSV file path is configured.");

            string fullTargetPath = Path.GetFullPath(_csvPath);
            string? targetDir = Path.GetDirectoryName(fullTargetPath);
            if (!string.IsNullOrWhiteSpace(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            CreateRollingBackup();

            var lines = new List<string>
            {
                "RecordID,FirstName,LastName,PersonnelType,ProcessingType,Role,DODID,Email,Phone,Supervisor,Notes,Completion,AttachmentFolder,DateSaved,StartDate,InProcessingCompletedTasks,OutProcessingCompletedTasks,CustomNiprTasks,CustomCompanyTasks,CustomRoleTasks,RemovedChecklistTasks,RenamedChecklistTasks,StatusNotes,IsArchived,EndDate,TaskAttachments"
            };

            foreach (var r in records ?? new List<PersonnelRecord>())
            {
                string inCompletedStr = string.Join(";", (r.InProcessingCompletedTasks ?? new List<string>()).Distinct());
                string outCompletedStr = string.Join(";", (r.OutProcessingCompletedTasks ?? new List<string>()).Distinct());
                string niprStr = string.Join(";", (r.CustomNiprTasks ?? new List<string>()).Distinct());
                string companyStr = string.Join(";", (r.CustomCompanyTasks ?? new List<string>()).Distinct());
                string roleStr = string.Join(";", (r.CustomRoleTasks ?? new List<string>()).Distinct());
                string removedStr = string.Join(";", (r.RemovedChecklistTasks ?? new List<string>()).Distinct());
                string renamedStr = string.Join(";", (r.RenamedChecklistTasks ?? new List<string>()).Distinct());
                string notesStr = (r.StatusNotes ?? string.Empty).Replace("\r", " ").Replace("\n", " ");

                string[] rowFields =
                {
                    EscapeCsvField(r.RecordID.ToString()),
                    EscapeCsvField(r.FirstName),
                    EscapeCsvField(r.LastName),
                    EscapeCsvField(r.PersonnelType),
                    EscapeCsvField(r.ProcessingType),
                    EscapeCsvField(r.Role),
                    EscapeCsvField(r.DODID),
                    EscapeCsvField(r.Email),
                    EscapeCsvField(r.Phone),
                    EscapeCsvField(r.Supervisor),
                    EscapeCsvField(r.Notes),
                    EscapeCsvField(r.Completion),
                    EscapeCsvField(r.AttachmentFolder),
                    EscapeCsvField(r.DateSaved),
                    EscapeCsvField(r.StartDate),
                    EscapeCsvField(inCompletedStr),
                    EscapeCsvField(outCompletedStr),
                    EscapeCsvField(niprStr),
                    EscapeCsvField(companyStr),
                    EscapeCsvField(roleStr),
                    EscapeCsvField(removedStr),
                    EscapeCsvField(renamedStr),
                    EscapeCsvField(notesStr),
                    EscapeCsvField(r.IsArchived.ToString()),
                    EscapeCsvField(r.EndDate),
                    EscapeCsvField(SerializeAttachments(r.TaskAttachments))
                };

                lines.Add(string.Join(",", rowFields));
            }

            string tempPath = $"{fullTargetPath}.{Guid.NewGuid():N}.tmp";

            try
            {
                File.WriteAllLines(tempPath, lines, System.Text.Encoding.UTF8);
                MoveTempFileWithRetry(tempPath, fullTargetPath, maxAttempts: 5, delayMs: 150);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { /* Ignore cleanup failure */ }
                }
            }
        }

        private static void MoveTempFileWithRetry(string tempPath, string destinationPath, int maxAttempts, int delayMs)
        {
            Exception? lastError = null;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    File.Move(tempPath, destinationPath, overwrite: true);
                    return;
                }
                catch (IOException ex) when (attempt < maxAttempts)
                {
                    lastError = ex;
                    System.Threading.Thread.Sleep(delayMs * attempt);
                }
                catch (UnauthorizedAccessException ex) when (attempt < maxAttempts)
                {
                    lastError = ex;
                    System.Threading.Thread.Sleep(delayMs * attempt);
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    break;
                }
            }

            throw new IOException($"Failed to replace '{destinationPath}' after {maxAttempts} attempts.", lastError);
        }

        


        public void SavePortalConfigSetting(string key, string value)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new ArgumentException("Setting key cannot be empty.", nameof(key));

            try
            {
                string configPath = GetResolvedConfigPath();
                string? configDir = Path.GetDirectoryName(configPath);
                if (!string.IsNullOrWhiteSpace(configDir))
                {
                    Directory.CreateDirectory(configDir);
                }

                XDocument doc;
                if (File.Exists(configPath))
                {
                    doc = XDocument.Load(configPath);
                    if (doc.Root == null)
                    {
                        doc.Add(new XElement("Configuration"));
                    }
                }
                else
                {
                    doc = new XDocument(new XElement("Configuration"));
                }

                var existing = doc.Root!
                    .Descendants("Setting")
                    .FirstOrDefault(el => string.Equals(el.Attribute("Key")?.Value, key, StringComparison.OrdinalIgnoreCase));

                if (existing != null)
                {
                    existing.SetAttributeValue("Key", key);
                    existing.SetAttributeValue("Value", value ?? string.Empty);
                }
                else
                {
                    doc.Root!.Add(new XElement("Setting",
                        new XAttribute("Key", key),
                        new XAttribute("Value", value ?? string.Empty)));
                }

                doc.Save(configPath);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Could not save config.xml: {ex.Message}", "Error", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }


        public void RemovePortalConfigSetting(string key)
        {
            string configPath = GetResolvedConfigPath();
            if (string.IsNullOrWhiteSpace(key) || !File.Exists(configPath))
                return;

            try
            {
                var doc = XDocument.Load(configPath);
                if (doc.Root == null) return;

                var matches = doc.Root
                    .Descendants("Setting")
                    .Where(el => string.Equals(el.Attribute("Key")?.Value, key, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (matches.Count > 0)
                {
                    foreach (var match in matches)
                    {
                        match.Remove();
                    }

                    doc.Save(configPath);
                }
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Could not update config.xml: {ex.Message}", "Error", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }


    }
}
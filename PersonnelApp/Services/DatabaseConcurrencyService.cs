using System;
using System.IO;
using System.Windows;

namespace PersonnelApp.Services
{
    public sealed class DatabaseConcurrencyService
    {
        private DateTime _loadedDbLastWriteUtc = DateTime.MinValue;
        private string? _activeLockFilePath;

        public void RecordSnapshot(string? csvPath)
        {
            if (!string.IsNullOrWhiteSpace(csvPath) && File.Exists(csvPath))
            {
                _loadedDbLastWriteUtc = File.GetLastWriteTimeUtc(csvPath);
            }
        }

        public string GetLockFilePath(string csvPath) => $"{csvPath}.lock";

        public void AcquireLock(string? csvPath, Window? ownerWindow = null)
        {
            ReleaseLock();

            if (string.IsNullOrWhiteSpace(csvPath)) return;

            string lockPath = GetLockFilePath(csvPath);
            try
            {
                if (File.Exists(lockPath))
                {
                    string existingInfo = File.ReadAllText(lockPath).Trim();

                    if (IsLockStale(lockPath, TimeSpan.FromHours(8)))
                    {
                        var clearResult = MessageBoxResult.Yes;
                        if (ownerWindow != null)
                        {
                            clearResult = MessageBox.Show(
                                ownerWindow,
                                $"A stale lock file was found:\n\n{existingInfo}\n\nClear this stale lock now?",
                                "Stale Lock Detected",
                                MessageBoxButton.YesNo,
                                MessageBoxImage.Question);
                        }

                        if (clearResult == MessageBoxResult.Yes)
                        {
                            TryClearStaleLock(lockPath, out _);
                        }
                    }
                    else if (!existingInfo.StartsWith(Environment.UserName + " |", StringComparison.OrdinalIgnoreCase))
                    {
                        if (ownerWindow != null)
                        {
                            MessageBox.Show(
                                ownerWindow,
                                $"Heads up: This database is currently open by another user:\n\n{existingInfo}\n\n" +
                                "You can still view records, but coordinate before saving to avoid OneDrive/SharePoint sync conflicts.",
                                "Shared Database In Use",
                                MessageBoxButton.OK,
                                MessageBoxImage.Warning);
                        }
                        else
                        {
                            MessageBox.Show(
                                $"Heads up: This database is currently open by another user:\n\n{existingInfo}\n\n" +
                                "You can still view records, but coordinate before saving to avoid OneDrive/SharePoint sync conflicts.",
                                "Shared Database In Use",
                                MessageBoxButton.OK,
                                MessageBoxImage.Warning);
                        }
                    }
                }

                string lockContent = $"{Environment.UserName} | {Environment.MachineName} | Opened {DateTime.Now:dd-MMM-yyyy HH:mm}";
                File.WriteAllText(lockPath, lockContent);
                _activeLockFilePath = lockPath;
            }
            catch
            {
                // Ignore transient file-sync lock errors
            }
        }

        public bool ConfirmSafeToSave(string? csvPath, Window? ownerWindow = null)
        {
            if (string.IsNullOrWhiteSpace(csvPath) || !File.Exists(csvPath) || _loadedDbLastWriteUtc == DateTime.MinValue)
            {
                return true;
            }

            DateTime currentDiskUtc = File.GetLastWriteTimeUtc(csvPath);

            // Allow a 2-second buffer for SharePoint/OneDrive timestamp rounding
            if ((currentDiskUtc - _loadedDbLastWriteUtc).TotalSeconds > 2)
            {
                string lockOwner = "another user";
                string lockPath = GetLockFilePath(csvPath);
                if (File.Exists(lockPath))
                {
                    try { lockOwner = File.ReadAllText(lockPath).Trim(); } catch { }
                }

                string message =
                    $"This database file was modified on disk at {currentDiskUtc.ToLocalTime():HH:mm:ss} " +
                    $"(last info: {lockOwner}).\n\n" +
                    "Saving now will overwrite those newer changes.\n\n" +
                    "• Yes = Overwrite with my changes\n" +
                    "• No = Save a conflict backup copy instead\n" +
                    "• Cancel = Abort save so I can reload first";

                var choice = ownerWindow != null
                    ? MessageBox.Show(ownerWindow, message, "Concurrent Edit Detected", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning)
                    : MessageBox.Show(message, "Concurrent Edit Detected", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);

                if (choice == MessageBoxResult.Cancel)
                {
                    return false;
                }

                if (choice == MessageBoxResult.No)
                {
                    string dir = Path.GetDirectoryName(csvPath) ?? AppDomain.CurrentDomain.BaseDirectory;
                    string name = Path.GetFileNameWithoutExtension(csvPath);
                    string conflictPath = Path.Combine(dir, $"{name}_CONFLICT_{Environment.UserName}_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
                    File.Copy(csvPath, conflictPath, overwrite: true);

                    string infoMsg = $"Saved a backup of the disk version to:\n{conflictPath}\n\nProceeding to save your changes.";
                    if (ownerWindow != null)
                    {
                        MessageBox.Show(ownerWindow, infoMsg, "Conflict Backup Created", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    else
                    {
                        MessageBox.Show(infoMsg, "Conflict Backup Created", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                }
            }

            return true;
        }

        public void ReleaseLock()
        {
            if (string.IsNullOrWhiteSpace(_activeLockFilePath)) return;

            try
            {
                if (File.Exists(_activeLockFilePath))
                {
                    string content = File.ReadAllText(_activeLockFilePath);
                    if (content.StartsWith(Environment.UserName + " |", StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(_activeLockFilePath);
                    }
                }
            }
            catch
            {
                // Ignore if SharePoint/OneDrive is syncing
            }
            finally
            {
                _activeLockFilePath = null;
            }
        }


        public bool IsLockStale(string? lockFilePath, TimeSpan? staleAfter = null)
        {
            if (string.IsNullOrWhiteSpace(lockFilePath) || !File.Exists(lockFilePath))
                return false;

            TimeSpan threshold = staleAfter ?? TimeSpan.FromHours(12);
            DateTime lastWrite = File.GetLastWriteTimeUtc(lockFilePath);
            return (DateTime.UtcNow - lastWrite) >= threshold;
        }

        public bool TryClearStaleLock(string? lockFilePath, out string? errorMessage)
        {
            errorMessage = null;

            if (string.IsNullOrWhiteSpace(lockFilePath))
                return true;

            if (!File.Exists(lockFilePath))
                return true;

            try
            {
                File.Delete(lockFilePath);
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }


        
    }
}
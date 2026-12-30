using System;
using System.IO;
using System.Linq;

namespace PersonnelApp.Services
{
    public sealed class LocalBackupService
    {
        public int MaxBackupsToKeep { get; set; } = 5;

        public string? CreateRollingBackup(string? csvFilePath)
        {
            if (string.IsNullOrWhiteSpace(csvFilePath) || !File.Exists(csvFilePath))
                return null;

            string? parentDir = Path.GetDirectoryName(csvFilePath);
            if (string.IsNullOrWhiteSpace(parentDir))
                return null;

            string backupDir = Path.Combine(parentDir, "Backups");
            Directory.CreateDirectory(backupDir);

            string baseName = Path.GetFileNameWithoutExtension(csvFilePath);
            string ext = Path.GetExtension(csvFilePath);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string backupPath = Path.Combine(backupDir, $"{baseName}_{stamp}{ext}");

            File.Copy(csvFilePath, backupPath, overwrite: true);
            PruneOldBackups(backupDir, baseName, ext);

            return backupPath;
        }

        private void PruneOldBackups(string backupDir, string baseName, string ext)
        {
            if (MaxBackupsToKeep < 1 || !Directory.Exists(backupDir))
                return;

            var files = Directory.GetFiles(backupDir, $"{baseName}_*{ext}")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Skip(MaxBackupsToKeep)
                .ToList();

            foreach (string oldFile in files)
            {
                try
                {
                    File.Delete(oldFile);
                }
                catch
                {
                    // Ignore transient file-in-use errors during cleanup
                }
            }
        }
    }
}
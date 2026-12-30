using System;
using System.IO;

namespace PersonnelApp.Services
{
    public class AdminAuditService
    {
        private readonly string _logFilePath;

        public AdminAuditService(string baseDataFolder)
        {
            Directory.CreateDirectory(baseDataFolder);
            _logFilePath = Path.Combine(baseDataFolder, "admin_audit.log");
        }

        public void LogAction(string action, string details)
        {
            try
            {
                string user = Environment.UserName;
                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{user}] {action}: {details}{Environment.NewLine}";
                File.AppendAllText(_logFilePath, line);
            }
            catch
            {
                // Keep UI non-blocking if log file is temporarily locked
            }
        }

        public string GetLogFilePath() => _logFilePath;
    }
}
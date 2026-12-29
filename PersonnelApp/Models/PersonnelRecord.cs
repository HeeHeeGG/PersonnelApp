using System;
using System.Collections.Generic;

namespace PersonnelApp.Models
{
    public class PersonnelRecord
    {
        public int RecordID { get; set; }
        
        public string FirstName { get; set; } = string.Empty;
        
        public string LastName { get; set; } = string.Empty;
        
        public string FullName => $"{FirstName} {LastName}".Trim();
        
        public string PersonnelType { get; set; } = string.Empty; // CTR, Mil, Civ

        public string StartDate { get; set; } = DateTime.Now.ToString("dd-MMM-yyyy");

        public string EndDate { get; set; } = string.Empty;
        
        public string Role { get; set; } = string.Empty;
        
        public string DODID { get; set; } = string.Empty;
        
        public string Supervisor { get; set; } = string.Empty;
        
        public string Email { get; set; } = string.Empty;
        
        public string Phone { get; set; } = string.Empty;
        
        public string ProcessingType { get; set; } = "In-Processing"; // In-Processing or Out-Processing
        
        public string Completion { get; set; } = "0%";

        public string StatusNotes { get; set; } = string.Empty;

        // Properties expected by services and actions
        public string Notes { get; set; } = string.Empty;
        public string AttachmentFolder { get; set; } = string.Empty;
        public string DateSaved { get; set; } = string.Empty;

        public bool IsArchived { get; set; } = false;

        // Custom user-added tasks per checklist category
        public List<string> CustomNiprTasks { get; set; } = new List<string>();
        public List<string> CustomCompanyTasks { get; set; } = new List<string>();
        public List<string> CustomRoleTasks { get; set; } = new List<string>();

        // Per-record tailoring for baseline or existing tasks
        public List<string> RemovedChecklistTasks { get; set; } = new List<string>();
        public List<string> RenamedChecklistTasks { get; set; } = new List<string>(); // Format: "OldName=>NewName"

        // Completed task tracking
        public List<string> CompletedTasks { get; set; } = new List<string>();
        public List<string> InProcessingCompletedTasks { get; set; } = new List<string>();
        public List<string> OutProcessingCompletedTasks { get; set; } = new List<string>();

        // Task-specific file attachments (Task Name -> Local Temp File Path)
        public Dictionary<string, string> TaskAttachments { get; set; } = new Dictionary<string, string>();
    }
}
using System;
using System.Collections.Generic;
using System.Linq;
using PersonnelApp.Models;

namespace PersonnelApp.Services
{
    public sealed class RecordWorkflowService
    {
        public int GetNextAvailableRecordId(IEnumerable<PersonnelRecord>? records)
        {
            int nextId = 1;
            if (records == null) return nextId;

            var existingIds = records
                .Select(r => r.RecordID)
                .OrderBy(id => id)
                .ToList();

            foreach (var id in existingIds)
            {
                if (id == nextId) nextId++;
                else if (id > nextId) break;
            }

            return nextId;
        }

        public PersonnelRecord CloneTemplateRecord(PersonnelRecord source, IEnumerable<PersonnelRecord>? existingRecords)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));

            string stamp = DateTime.Now.ToString("dd-MMM-yyyy");
            int nextId = GetNextAvailableRecordId(existingRecords);

            return new PersonnelRecord
            {
                RecordID = nextId,
                FirstName = string.Empty,
                LastName = string.Empty,
                PersonnelType = source.PersonnelType ?? string.Empty,
                StartDate = stamp,
                EndDate = string.Empty,
                Role = source.Role ?? string.Empty,
                DODID = string.Empty,
                Supervisor = source.Supervisor ?? string.Empty,
                Email = string.Empty,
                Phone = string.Empty,
                ProcessingType = source.ProcessingType ?? "In-Processing",
                Completion = "0%",
                Notes = string.Empty,
                AttachmentFolder = string.Empty,
                DateSaved = stamp,
                IsArchived = false,
                StatusNotes = $"[System] Cloned template from Record #{source.RecordID} on {stamp}.",
                CustomNiprTasks = new List<string>(source.CustomNiprTasks ?? new List<string>()),
                CustomCompanyTasks = new List<string>(source.CustomCompanyTasks ?? new List<string>()),
                CustomRoleTasks = new List<string>(source.CustomRoleTasks ?? new List<string>()),
                RemovedChecklistTasks = new List<string>(source.RemovedChecklistTasks ?? new List<string>()),
                RenamedChecklistTasks = new List<string>(source.RenamedChecklistTasks ?? new List<string>())
            };
        }

        public void BeginOutProcessing(PersonnelRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));

            string stamp = DateTime.Now.ToString("dd-MMM-yyyy");
            record.ProcessingType = "Out-Processing";
            record.OutProcessingCompletedTasks ??= new List<string>();
            record.DateSaved = stamp;

            string outNote = $"[System] Started Out-Processing on {stamp}.";
            record.StatusNotes = string.IsNullOrWhiteSpace(record.StatusNotes)
                ? outNote
                : $"{record.StatusNotes} | {outNote}";
        }


        public void CompleteOffboardingAndArchive(PersonnelRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));

            string stamp = DateTime.Now.ToString("dd-MMM-yyyy");
            record.ProcessingType = "Out-Processing";
            record.IsArchived = true;
            record.DateSaved = stamp; // Starts the 180-day PII retention clock

            string note = $"[System] Completed offboarding & archived on {stamp}.";
            record.StatusNotes = string.IsNullOrWhiteSpace(record.StatusNotes)
                ? note
                : $"{record.StatusNotes} | {note}";
        }

        public List<PersonnelRecord> FindPotentialDuplicates(
            IEnumerable<PersonnelRecord>? records,
            string? dodId,
            string? firstName,
            string? lastName,
            int? excludeRecordId = null)
        {
            if (records == null) return new List<PersonnelRecord>();

            string cleanDod = (dodId ?? string.Empty).Trim();
            string cleanFirst = (firstName ?? string.Empty).Trim();
            string cleanLast = (lastName ?? string.Empty).Trim();

            return records.Where(r =>
            {
                if (r == null) return false;
                if (excludeRecordId.HasValue && r.RecordID == excludeRecordId.Value) return false;

                bool dodMatch = !string.IsNullOrWhiteSpace(cleanDod) &&
                                !string.IsNullOrWhiteSpace(r.DODID) &&
                                string.Equals(r.DODID.Trim(), cleanDod, StringComparison.OrdinalIgnoreCase);

                bool nameMatch = !string.IsNullOrWhiteSpace(cleanFirst) &&
                                 !string.IsNullOrWhiteSpace(cleanLast) &&
                                 !string.IsNullOrWhiteSpace(r.FirstName) &&
                                 !string.IsNullOrWhiteSpace(r.LastName) &&
                                 string.Equals(r.FirstName.Trim(), cleanFirst, StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(r.LastName.Trim(), cleanLast, StringComparison.OrdinalIgnoreCase);

                return dodMatch || nameMatch;
            }).ToList();
        }

        public void ReturnToInProcessing(PersonnelRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));

            string stamp = DateTime.Now.ToString("dd-MMM-yyyy");
            record.ProcessingType = "In-Processing";
            record.IsArchived = false;
            record.DateSaved = stamp;

            string note = $"[System] Returned to In-Processing on {stamp}.";
            record.StatusNotes = string.IsNullOrWhiteSpace(record.StatusNotes)
                ? note
                : $"{record.StatusNotes} | {note}";
        }


    }
}
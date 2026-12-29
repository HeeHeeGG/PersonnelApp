using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using iText.Forms;
using iText.Forms.Fields;
using iText.Kernel.Pdf;
using PersonnelApp.Models;

namespace PersonnelApp.Services
{
    public class PdfAutomationService
    {
        private readonly string? _baseDirectory;

        public PdfAutomationService(string? baseDirectory = null)
        {
            _baseDirectory = string.IsNullOrWhiteSpace(baseDirectory) ? null : baseDirectory.Trim();
        }

        public string GenerateCompletedChecklist(
            PersonnelRecord record,
            string defaultSignerName,
            bool isGms,
            bool isMe,
            bool isAustability,
            bool isEcops)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));

            bool isOutProcessing = string.Equals(record.ProcessingType, "Out-Processing", StringComparison.OrdinalIgnoreCase);

            string inProcFileName = "GPMS 4060-06 Site In-Processing Checklist.pdf";
            string outProcFileName = "GPMS 4015-8 Site Out-Processing Checklist.pdf";

            string? inProcessingPdf = ResolveTemplateFile(inProcFileName);
            string? outProcessingPdf = ResolveTemplateFile(outProcFileName);

            string? inputPdf = isOutProcessing && outProcessingPdf != null
                ? outProcessingPdf
                : inProcessingPdf;

            if (inputPdf == null || !File.Exists(inputPdf))
            {
                throw new FileNotFoundException(
                    $"Could not locate checklist PDF template ('{(isOutProcessing ? outProcFileName : inProcFileName)}'). " +
                    $"Place it in the active database folder, a 'Templates' subfolder, or next to the application.");
            }

            string rootFolder = _baseDirectory ?? AppContext.BaseDirectory;
            string outputDir = Path.Combine(rootFolder, "Documents", "Completed");
            Directory.CreateDirectory(outputDir);

            string safeLastName = SanitizeFileNamePart(record.LastName, "Record");
            string filePrefix = isOutProcessing ? "Completed_OutProc" : "Completed_GPMS";
            string desiredFileName = $"{filePrefix}_{record.RecordID}_{safeLastName}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf";
            string outputPdf = GetAvailableOutputPath(outputDir, desiredFileName);

            var relevantCompletedTasks = isOutProcessing
                ? (record.OutProcessingCompletedTasks ?? new List<string>())
                : (record.InProcessingCompletedTasks ?? new List<string>());

            using (PdfDocument pdf = new(new PdfReader(inputPdf), new PdfWriter(outputPdf)))
            {
                PdfAcroForm form = PdfAcroForm.GetAcroForm(pdf, true);
                var allFields = form.GetAllFormFields();

                foreach (var fieldEntry in allFields)
                {
                    string fieldName = fieldEntry.Key;
                    PdfFormField field = fieldEntry.Value;

                    // 1. Map Header & Personal Info Fields
                    if (field is PdfTextFormField)
                    {
                        if (fieldName.Equals("First", StringComparison.OrdinalIgnoreCase))
                            field.SetValue(record.FirstName ?? string.Empty);
                        else if (fieldName.Equals("Last", StringComparison.OrdinalIgnoreCase))
                            field.SetValue(record.LastName ?? string.Empty);
                        else if (fieldName.Equals("Job Title", StringComparison.OrdinalIgnoreCase))
                            field.SetValue(record.Role ?? string.Empty);
                        else if (fieldName.Equals("Supervisor / Lead", StringComparison.OrdinalIgnoreCase))
                            field.SetValue(record.Supervisor ?? string.Empty);
                    }

                    // 2. Map Specific Contract Checkboxes based on user prompt choices
                    if (field is PdfButtonFormField)
                    {
                        if (fieldName.Equals("Contract Review GMS", StringComparison.OrdinalIgnoreCase) && isGms)
                        {
                            field.SetValue("On");
                        }
                        else if (fieldName.Equals("ME", StringComparison.OrdinalIgnoreCase) && isMe)
                        {
                            field.SetValue("On");
                        }
                        else if (fieldName.Equals("Austability", StringComparison.OrdinalIgnoreCase) && isAustability)
                        {
                            field.SetValue("On");
                        }
                        else if (fieldName.Equals("ECOPS", StringComparison.OrdinalIgnoreCase) && isEcops)
                        {
                            field.SetValue("On");
                        }

                        // Check completed tasks matching the active processing direction
                        bool isCompleted = relevantCompletedTasks.Any(t =>
                            !string.IsNullOrWhiteSpace(t) &&
                            fieldName.Contains(t, StringComparison.OrdinalIgnoreCase));
                        if (isCompleted)
                        {
                            field.SetValue("On");
                        }
                    }

                    // 3. Map Certifiers
                    if (fieldName.StartsWith("Certifier", StringComparison.OrdinalIgnoreCase) && field is PdfTextFormField)
                    {
                        string signer = string.IsNullOrWhiteSpace(defaultSignerName) ? (record.Supervisor ?? string.Empty) : defaultSignerName;
                        field.SetValue(signer);

                        string rowIdentifier = new string(fieldName.Where(char.IsDigit).ToArray());
                        if (!string.IsNullOrEmpty(rowIdentifier) && fieldName.Length > 9)
                        {
                            string matchingDate = "Date Signature" + fieldName.Substring(9);
                            var dateField = form.GetField(matchingDate) ?? form.GetField($"Date SignatureRow{rowIdentifier}");
                            dateField?.SetValue(DateTime.Now.ToString("MM/dd/yyyy"));
                        }
                    }
                }

                // NOTE: Leave form.FlattenFields() commented out if you want users
                // to still be able to edit the PDF in PDF-XChange afterwards!
                // form.FlattenFields();
            }

            return outputPdf;
        }

        private string? ResolveTemplateFile(string fileName)
        {
            var candidates = new List<string>();

            if (!string.IsNullOrWhiteSpace(_baseDirectory))
            {
                candidates.Add(Path.Combine(_baseDirectory, fileName));
                candidates.Add(Path.Combine(_baseDirectory, "Templates", fileName));
                candidates.Add(Path.Combine(_baseDirectory, "Documents", fileName));
            }

            candidates.Add(Path.Combine(AppContext.BaseDirectory, fileName));
            candidates.Add(Path.Combine(AppContext.BaseDirectory, "Templates", fileName));
            candidates.Add(Path.Combine(AppContext.BaseDirectory, "Documents", fileName));

            return candidates.FirstOrDefault(File.Exists);
        }

        private static string SanitizeFileNamePart(string? value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;

            char[] invalid = Path.GetInvalidFileNameChars();
            string cleaned = new string(value.Trim().Where(c => !invalid.Contains(c)).ToArray())
                .TrimEnd('.', ' ');

            return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
        }

        private static string GetAvailableOutputPath(string directory, string desiredFileName)
        {
            string candidate = Path.Combine(directory, desiredFileName);
            if (!File.Exists(candidate)) return candidate;

            try
            {
                using var fs = new FileStream(candidate, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return candidate;
            }
            catch (IOException)
            {
                string stem = Path.GetFileNameWithoutExtension(desiredFileName);
                string ext = Path.GetExtension(desiredFileName);
                return Path.Combine(directory, $"{stem}_copy{ext}");
            }
        }
    }
}
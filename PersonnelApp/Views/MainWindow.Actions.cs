using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using PersonnelApp.Models;
using System.Windows.Input;
using PersonnelApp.Services;
using System.Collections.ObjectModel;

namespace PersonnelApp.Views
{
    public partial class MainWindow : Window
    {
        private void BtnLoad_Click(object sender, RoutedEventArgs e)
        {
            LoadData();
            MessageBox.Show($"Loaded {_allRecords.Count} records.", "Data Loaded", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnClearFields_Click(object sender, RoutedEventArgs e)
        {
            _selectedRecord = null;
            _isUpdatingUI = true;

            if (TxtRecordId != null) TxtRecordId.Text = "Auto-Generated";
            TxtFirstName.Clear();
            TxtLastName.Clear();
            TxtRole.Clear();
            TxtDodId.Clear();
            TxtSupervisor.Clear();
            TxtEmail.Clear();
            TxtPhone.Clear();
            TxtStatusNotes.Clear();
            if (CmbPersonnelType.Items.Count > 0) CmbPersonnelType.SelectedIndex = 0;
            if (CmbProcessingType.Items.Count > 0) CmbProcessingType.SelectedIndex = 0;
            if (CmbChecklistSelector.Items.Count > 0) CmbChecklistSelector.SelectedIndex = 0;

            _isUpdatingUI = false;
            RebuildChecklistUI();
        }

        private void BtnSaveRecord_Click(object sender, RoutedEventArgs e)
        {
            SyncFormToRecord();

            if (_selectedRecord != null)
            {
                var dupes = _workflowService.FindPotentialDuplicates(
                    _allRecords,
                    _selectedRecord.DODID,
                    _selectedRecord.FirstName,
                    _selectedRecord.LastName,
                    excludeRecordId: _selectedRecord.RecordID);

                if (dupes.Count > 0)
                {
                    string matchSummary = string.Join(
                        "\n",
                        dupes.Take(5).Select(d => $"• #{d.RecordID}: {d.FullName} (ID: {d.DODID}, {d.ProcessingType}, Archived: {d.IsArchived})"));

                    var proceed = MessageBox.Show(
                        $"Potential duplicate record(s) found:\n\n{matchSummary}\n\nSave this record anyway?",
                        "Duplicate Warning",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (proceed != MessageBoxResult.Yes)
                        return;
                }
            }

            if (!SaveAllRecordsSafely())
                return;

            ApplyFilter();
            MessageBox.Show("Personnel record and checklist states saved successfully!", "Saved", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnDuplicateRecord_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a personnel record to duplicate.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var clone = _workflowService.CloneTemplateRecord(_selectedRecord, _allRecords);
            _allRecords.Add(clone);

            if (!SaveAllRecordsSafely())
            {
                _allRecords.Remove(clone);
                return;
            }

            SyncAuditServiceToActiveDatabase();
            _auditService?.LogAction("RECORD_DUPLICATED", $"Duplicated Record #{_selectedRecord.RecordID} into new Record #{clone.RecordID} (Role: '{clone.Role}').");

            ApplyFilter();
            LoadRecordIntoForm(clone);
            UpdateContractorTrackerUI();

            if (TxtFirstName != null) TxtFirstName.Focus();

            MessageBox.Show(
                $"Created new template record #{clone.RecordID} with role/checklist settings from {_selectedRecord.FullName}.\n\nEnter the new person's name and details, then save.",
                "Record Duplicated",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void BtnStartOutProcessing_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a personnel record first.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_selectedRecord.IsArchived)
            {
                MessageBox.Show("Restore this record from the Archive tab before starting out-processing.", "Record Archived", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (string.Equals(_selectedRecord.ProcessingType, "Out-Processing", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show($"{_selectedRecord.FullName} is already set to Out-Processing.", "Already Out-Processing", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                $"Start Out-Processing for {_selectedRecord.FullName}?\n\n" +
                "• Processing Type will switch to Out-Processing\n" +
                "• In-Processing completion history is preserved\n" +
                "• Out-Processing checklist will load for offboarding",
                "Confirm Start Out-Processing",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            if (!SaveAllRecordsSafely())
                return;

            _workflowService.BeginOutProcessing(_selectedRecord);
            _service.SaveRecords(_allRecords.ToList());
            _concurrencyService.RecordSnapshot(_service?.CurrentCsvPath);

            _isUpdatingUI = true;
            try
            {
                SetComboBoxItem(CmbProcessingType, "Out-Processing");
                if (TxtStatusNotes != null) TxtStatusNotes.Text = _selectedRecord.StatusNotes;
            }
            finally
            {
                _isUpdatingUI = false;
            }

            RebuildChecklistUI();
            UpdateProgress();

            SyncAuditServiceToActiveDatabase();
            _auditService?.LogAction("OUT_PROCESSING_STARTED", $"Started Out-Processing for '{_selectedRecord.FullName}' (ID: {_selectedRecord.RecordID}).");

            ApplyFilter();
            MessageBox.Show($"Out-Processing started for {_selectedRecord.FullName}.", "Out-Processing Started", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnCompleteOffboarding_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a personnel record first.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_selectedRecord.IsArchived)
            {
                MessageBox.Show($"{_selectedRecord.FullName} is already in the Archive tab.", "Already Archived", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string? preFlightWarning = BuildPreFlightWarning(_selectedRecord, "completing offboarding");
            if (preFlightWarning != null)
            {
                var warnResult = MessageBox.Show(
                    preFlightWarning,
                    "Offboarding Pre-Flight Check",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (warnResult != MessageBoxResult.Yes) return;
            }

            var confirm = MessageBox.Show(
                $"Complete offboarding and move {_selectedRecord.FullName} to the Archive tab?\n\n" +
                "• Sets Processing Type to Out-Processing\n" +
                "• Marks record Archived and starts the 180-day retention clock",
                "Confirm Complete Offboarding",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            if (!SaveAllRecordsSafely())
                return;

            _workflowService.CompleteOffboardingAndArchive(_selectedRecord);
            _service.SaveRecords(_allRecords.ToList());
            _concurrencyService.RecordSnapshot(_service?.CurrentCsvPath);

            SyncAuditServiceToActiveDatabase();
            _auditService?.LogAction("OFFBOARDING_COMPLETED_ARCHIVED", $"Completed offboarding and archived '{_selectedRecord.FullName}' (ID: {_selectedRecord.RecordID}).");

            _selectedRecord = null;
            ClearFormFields();
            RefreshAllViews();

            MessageBox.Show("Offboarding completed and record moved to the Archive tab.", "Offboarding Complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnReturnToInProcessing_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a personnel record first.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (string.Equals(_selectedRecord.ProcessingType, "In-Processing", StringComparison.OrdinalIgnoreCase) && !_selectedRecord.IsArchived)
            {
                MessageBox.Show($"{_selectedRecord.FullName} is already active in In-Processing.", "Already In-Processing", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                $"Return {_selectedRecord.FullName} to active In-Processing?\n\n" +
                "• Sets Processing Type to In-Processing\n" +
                "• Restores record to active view if archived\n" +
                "• Preserves existing checklist completion history",
                "Confirm Return to In-Processing",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            if (!SaveAllRecordsSafely())
                return;

            _workflowService.ReturnToInProcessing(_selectedRecord);
            _service.SaveRecords(_allRecords.ToList());
            _concurrencyService.RecordSnapshot(_service?.CurrentCsvPath);

            _isUpdatingUI = true;
            try
            {
                SetComboBoxItem(CmbProcessingType, "In-Processing");
                if (TxtStatusNotes != null) TxtStatusNotes.Text = _selectedRecord.StatusNotes;
            }
            finally
            {
                _isUpdatingUI = false;
            }

            RebuildChecklistUI();
            UpdateProgress();

            SyncAuditServiceToActiveDatabase();
            _auditService?.LogAction("RETURNED_TO_IN_PROCESSING", $"Returned '{_selectedRecord.FullName}' (ID: {_selectedRecord.RecordID}) to In-Processing.");

            RefreshAllViews();

            MessageBox.Show($"{_selectedRecord.FullName} is back in active In-Processing.", "Updated", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void ResetStalledFilter()
        {
            _onlyStalled = false;

            if (BtnStalledFilter != null)
            {
                BtnStalledFilter.Background = SystemColors.ControlBrush;
                BtnStalledFilter.FontWeight = FontWeights.Normal;
            }
        }

        private void BtnResetFilters_Click(object sender, RoutedEventArgs e)
        {
            if (TxtSearchBox != null) TxtSearchBox.Text = string.Empty;
            if (CmbSearchField != null && CmbSearchField.Items.Count > 0) CmbSearchField.SelectedIndex = 0;

            _completionFilterMode = CompletionFilterMode.All;
            UpdateCompletionFilterButtons();

            ResetActionRequiredFilter();
            ResetStalledFilter();
            ApplyFilter();
        }

        private void BtnExportCsv_Click(object sender, RoutedEventArgs e)
        {
            SyncFormToRecord();
            if (!SaveAllRecordsSafely())
                return;

            MessageBox.Show("Records exported to PersonnelRecords.csv successfully!", "Exported", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnDeleteRecord_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a record to delete.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var result = MessageBox.Show($"Are you sure you want to delete {_selectedRecord.FullName}?", "Confirm Delete", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result == MessageBoxResult.Yes)
            {
                if (!SaveAllRecordsSafely())
                    return;

                _allRecords.Remove(_selectedRecord);

                ApplyFilter();
                BtnClearFields_Click(sender, e);
                MessageBox.Show("Record deleted successfully.", "Deleted", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void BtnEditTasks_Click(object sender, RoutedEventArgs e)
        {
            if (!_isAdminMode)
            {
                MessageBox.Show("Switch to Admin Mode to add, edit, or delete checklist tasks.", "Admin Mode Required", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a personnel record first before adding custom tasks.", "Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Window inputWindow = new Window
            {
                Title = "Add Custom Task",
                Width = 350,
                Height = 160,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize
            };

            StackPanel panel = new StackPanel { Margin = new Thickness(15) };
            panel.Children.Add(new TextBlock { Text = "Enter New Task Name:", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 5) });

            TextBox txtTaskName = new TextBox { Height = 26, Margin = new Thickness(0, 0, 0, 15) };
            panel.Children.Add(txtTaskName);

            StackPanel btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button btnAdd = new Button { Content = "Add", Width = 75, Height = 26, Margin = new Thickness(0, 0, 10, 0), IsDefault = true };
            Button btnCancel = new Button { Content = "Cancel", Width = 75, Height = 26, IsCancel = true };

            btnAdd.Click += (s, args) =>
            {
                string taskName = txtTaskName.Text.Trim();
                if (string.IsNullOrWhiteSpace(taskName))
                {
                    MessageBox.Show("Task name cannot be empty.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                int selectedIndex = CmbChecklistSelector?.SelectedIndex ?? 0;
                _checklistService.AddTask(_selectedRecord, selectedIndex, taskName);
                _service.SaveRecords(_allRecords.ToList());
                RefreshSelectedRecordReference();

                inputWindow.DialogResult = true;
            };

            btnPanel.Children.Add(btnAdd);
            btnPanel.Children.Add(btnCancel);
            panel.Children.Add(btnPanel);

            inputWindow.Content = panel;

            // Rebuild on the UI thread after modal dialog closes so layout updates immediately
            if (inputWindow.ShowDialog() == true)
            {
                RebuildChecklistUI();
                UpdateProgress();
            }
        }

        private void BtnEditExistingTask_Click(object sender, RoutedEventArgs e)
        {
            if (!_isAdminMode)
            {
                MessageBox.Show("Switch to Admin Mode to add, edit, or delete checklist tasks.", "Admin Mode Required", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a personnel record first.", "Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int selectedIndex = CmbChecklistSelector?.SelectedIndex ?? 0;
            string role = GetEffectiveRole(_selectedRecord);
            string processingType = GetEffectiveProcessingType(_selectedRecord);
            bool includeRenewal = ShouldIncludeRenewalTicket(_selectedRecord);

            var editableTasks = _checklistService.GetEffectiveTasks(
                _selectedRecord,
                selectedIndex,
                role,
                processingType,
                includeRenewal
            );

            if (editableTasks == null || editableTasks.Count == 0)
            {
                MessageBox.Show("There are no tasks available to edit for this checklist.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            Window editWindow = new Window
            {
                Title = "Edit Checklist Task",
                Width = 380,
                Height = 220,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize
            };

            StackPanel panel = new StackPanel { Margin = new Thickness(15) };
            panel.Children.Add(new TextBlock { Text = "Select Task to Edit:", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 5) });

            ComboBox taskDropdown = new ComboBox
            {
                ItemsSource = editableTasks,
                SelectedIndex = 0,
                Height = 26,
                Margin = new Thickness(0, 0, 0, 10)
            };
            panel.Children.Add(taskDropdown);

            panel.Children.Add(new TextBlock { Text = "New Task Name:", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 5, 0, 5) });

            TextBox txtNewName = new TextBox
            {
                Height = 26,
                Margin = new Thickness(0, 0, 0, 15),
                Text = taskDropdown.SelectedItem?.ToString() ?? string.Empty
            };
            panel.Children.Add(txtNewName);

            taskDropdown.SelectionChanged += (s, args) =>
            {
                if (taskDropdown.SelectedItem != null)
                {
                    txtNewName.Text = taskDropdown.SelectedItem.ToString();
                }
            };

            StackPanel btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button btnSave = new Button { Content = "Save", Width = 75, Height = 26, Margin = new Thickness(0, 0, 10, 0), IsDefault = true };
            Button btnCancel = new Button { Content = "Cancel", Width = 75, Height = 26, IsCancel = true };

            btnSave.Click += (s, args) =>
            {
                string? selectedTask = taskDropdown.SelectedItem?.ToString();
                string updatedName = txtNewName.Text.Trim();

                if (string.IsNullOrWhiteSpace(updatedName))
                {
                    MessageBox.Show("Task name cannot be empty.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (!string.IsNullOrEmpty(selectedTask) && !string.Equals(selectedTask, updatedName, StringComparison.Ordinal))
                {
                    _checklistService.RenameTask(
                        _selectedRecord,
                        selectedIndex,
                        role,
                        processingType,
                        includeRenewal,
                        selectedTask,
                        updatedName
                    );

                    _service.SaveRecords(_allRecords.ToList());
                    RefreshSelectedRecordReference();
                    editWindow.DialogResult = true;
                }
            };

            btnPanel.Children.Add(btnSave);
            btnPanel.Children.Add(btnCancel);
            panel.Children.Add(btnPanel);

            editWindow.Content = panel;

            if (editWindow.ShowDialog() == true)
            {
                RebuildChecklistUI();
                UpdateProgress();
            }
        }

        private void BtnDeleteTask_Click(object sender, RoutedEventArgs e)
        {
            if (!_isAdminMode)
            {
                MessageBox.Show("Switch to Admin Mode to add, edit, or delete checklist tasks.", "Admin Mode Required", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a personnel record first.", "Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int selectedIndex = CmbChecklistSelector?.SelectedIndex ?? 0;
            string role = GetEffectiveRole(_selectedRecord);
            string processingType = GetEffectiveProcessingType(_selectedRecord);
            bool includeRenewal = ShouldIncludeRenewalTicket(_selectedRecord);

            var targetTasks = _checklistService.GetEffectiveTasks(
                _selectedRecord,
                selectedIndex,
                role,
                processingType,
                includeRenewal
            );

            if (targetTasks == null || targetTasks.Count == 0)
            {
                MessageBox.Show("There are no tasks in this checklist to delete.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var deleteWindow = new Window
            {
                Title = "Delete Checklist Tasks",
                Width = 420,
                Height = 360,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize
            };

            var mainGrid = new Grid { Margin = new Thickness(15) };
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var lblTitle = new TextBlock
            {
                Text = "Select tasks to remove from this record's checklist:",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(lblTitle, 0);
            mainGrid.Children.Add(lblTitle);

            var selectionBar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 8)
            };
            var btnSelectAll = new Button
            {
                Content = "Select All",
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(0, 0, 8, 0)
            };
            var btnUnselectAll = new Button
            {
                Content = "Unselect All",
                Padding = new Thickness(10, 3, 10, 3)
            };
            selectionBar.Children.Add(btnSelectAll);
            selectionBar.Children.Add(btnUnselectAll);
            Grid.SetRow(selectionBar, 1);
            mainGrid.Children.Add(selectionBar);

            var scrollViewer = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var stackPanel = new StackPanel();
            var checkBoxMap = new Dictionary<CheckBox, string>();

            foreach (var task in targetTasks)
            {
                var chk = new CheckBox
                {
                    Content = task,
                    Margin = new Thickness(0, 5, 0, 5),
                    FontSize = 13
                };
                checkBoxMap[chk] = task;
                stackPanel.Children.Add(chk);
            }

            btnSelectAll.Click += (_, _) =>
            {
                foreach (var chk in checkBoxMap.Keys)
                {
                    chk.IsChecked = true;
                }
            };

            btnUnselectAll.Click += (_, _) =>
            {
                foreach (var chk in checkBoxMap.Keys)
                {
                    chk.IsChecked = false;
                }
            };

            scrollViewer.Content = stackPanel;
            Grid.SetRow(scrollViewer, 2);
            mainGrid.Children.Add(scrollViewer);

            var btnDelete = new Button
            {
                Content = "Delete Selected Tasks",
                Height = 32,
                Background = new SolidColorBrush(Color.FromRgb(255, 68, 68)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 12, 0, 0)
            };
            Grid.SetRow(btnDelete, 3);

            int removedCount = 0;

            btnDelete.Click += (s, args) =>
            {
                var tasksToRemove = checkBoxMap
                    .Where(pair => pair.Key.IsChecked == true)
                    .Select(pair => pair.Value)
                    .ToList();

                if (tasksToRemove.Count == 0)
                {
                    MessageBox.Show("Please check at least one task to delete.", "Selection Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                _checklistService.RemoveTasks(
                    _selectedRecord,
                    selectedIndex,
                    role,
                    processingType,
                    includeRenewal,
                    tasksToRemove
                );

                _service.SaveRecords(_allRecords.ToList());
                RefreshSelectedRecordReference();
                removedCount = tasksToRemove.Count;
                deleteWindow.DialogResult = true;
            };

            mainGrid.Children.Add(btnDelete);
            deleteWindow.Content = mainGrid;

            if (deleteWindow.ShowDialog() == true)
            {
                RebuildChecklistUI();
                UpdateProgress();
                MessageBox.Show($"Successfully removed {removedCount} task(s).", "Tasks Deleted", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void BtnUploadDocument_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select or save a personnel record before uploading documents.", "Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var openDlg = new OpenFileDialog
            {
                Title = $"Select Document to Upload for {_selectedRecord.FullName}",
                Multiselect = false
            };

            if (openDlg.ShowDialog() == true)
            {
                try
                {
                    SyncAuditServiceToActiveDatabase();
                    string personDir = GetPersonnelAttachmentDirectory(_selectedRecord, createIfMissing: true);
                    string fileName = Path.GetFileName(openDlg.FileName);
                    string destinationPath = Path.Combine(personDir, fileName);

                    File.Copy(openDlg.FileName, destinationPath, true);
                    _selectedRecord.AttachmentFolder = personDir;

                    _service.SaveRecords(_allRecords.ToList());
                    _auditService?.LogAction("DOCUMENT_UPLOADED", $"Uploaded '{fileName}' for '{_selectedRecord.FullName}' to '{personDir}'.");

                    MessageBox.Show($"Document successfully uploaded and saved to:\n{destinationPath}", "Upload Success", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Could not upload document: {ex.Message}", "Upload Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void BtnAttachmentsFolder_Click(object sender, RoutedEventArgs e)
        {
            SyncAuditServiceToActiveDatabase();
            OpenAttachmentsFolder();
        }

        private void BtnUsefulLinks_Click(object sender, RoutedEventArgs e)
        {
            var config = _service.LoadPortalConfig();
            string htmlPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UsefulLinks.html");

            var htmlContent = new System.Text.StringBuilder();
            htmlContent.AppendLine("<!DOCTYPE html>");
            htmlContent.AppendLine("<html><head><title>Personnel Portal - Useful Links</title>");
            htmlContent.AppendLine("<style>");
            htmlContent.AppendLine("body { font-family: Arial, sans-serif; margin: 40px; background-color: #f4f6f9; color: #333; }");
            htmlContent.AppendLine(".container { max-width: 650px; margin: auto; background: white; padding: 30px; border-radius: 8px; box-shadow: 0 2px 10px rgba(0,0,0,0.1); }");
            htmlContent.AppendLine("h2 { color: #0056b3; border-bottom: 2px solid #eaeaea; padding-bottom: 10px; margin-top: 0; }");
            htmlContent.AppendLine("p.subtitle { color: #666; font-size: 14px; margin-bottom: 20px; }");
            htmlContent.AppendLine("ul { list-style-type: none; padding: 0; }");
            htmlContent.AppendLine("li { margin: 12px 0; }");
            htmlContent.AppendLine("a { display: block; padding: 14px 18px; background: #e6f2ff; color: #0056b3; text-decoration: none; border-radius: 6px; font-weight: bold; transition: background 0.2s, transform 0.1s; }");
            htmlContent.AppendLine("a:hover { background: #cce5ff; transform: translateY(-1px); }");
            htmlContent.AppendLine(".no-links { color: #666; font-style: italic; }");
            htmlContent.AppendLine("</style></head><body>");
            htmlContent.AppendLine("<div class=\"container\">");
            htmlContent.AppendLine("<h2>Personnel Portal & SharePoint Links</h2>");
            htmlContent.AppendLine("<p class=\"subtitle\">Click any link below to access portal tools, document repositories, or SharePoint upload locations.</p>");

            if (config.Count > 0)
            {
                htmlContent.AppendLine("<ul>");
                foreach (var kv in config)
                {
                    string linkName = System.Net.WebUtility.HtmlEncode(kv.Key);
                    string linkUrl = System.Net.WebUtility.HtmlEncode(kv.Value);
                    htmlContent.AppendLine($"<li><a href=\"{linkUrl}\" target=\"_blank\">📁 {linkName}</a></li>");
                }
                htmlContent.AppendLine("</ul>");
            }
            else
            {
                htmlContent.AppendLine("<p class=\"no-links\">No links configured. Please update your config.xml file.</p>");
            }

            htmlContent.AppendLine("</div></body></html>");

            try
            {
                File.WriteAllText(htmlPath, htmlContent.ToString());
                Process.Start(new ProcessStartInfo(htmlPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open web page: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }


        private void BtnCopyChecklistSummary_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a personnel record first.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string role = GetEffectiveRole(_selectedRecord);
            string procType = GetEffectiveProcessingType(_selectedRecord);
            bool includeRenewal = ShouldIncludeRenewalTicket(_selectedRecord);

            var completedList = procType.Equals("Out-Processing", StringComparison.OrdinalIgnoreCase)
                ? (_selectedRecord.OutProcessingCompletedTasks ?? new List<string>())
                : (_selectedRecord.InProcessingCompletedTasks ?? new List<string>());
            var completedSet = new HashSet<string>(completedList, StringComparer.OrdinalIgnoreCase);

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"Checklist Summary: {_selectedRecord.FullName} (ID: {_selectedRecord.RecordID})");
            sb.AppendLine($"Role: {(string.IsNullOrWhiteSpace(role) ? "N/A" : role)} | Stage: {procType} | Progress: {_selectedRecord.Completion ?? "0%"}");
            sb.AppendLine("----------------------------------------");

            string[] sectionNames = { "NIPR Checklist", "Initial Processing Checklist", "GIS / Role Checklist" };

            for (int i = 0; i < sectionNames.Length; i++)
            {
                var tasks = _checklistService.GetEffectiveTasks(_selectedRecord, i, role, procType, includeRenewal);
                int doneCount = tasks.Count(t => completedSet.Contains(t));

                sb.AppendLine();
                sb.AppendLine($"[{sectionNames[i]}] ({doneCount}/{tasks.Count})");

                foreach (var task in tasks)
                {
                    string mark = completedSet.Contains(task) ? "[x]" : "[ ]";
                    sb.AppendLine($"  {mark} {task}");
                }
            }

            Clipboard.SetText(sb.ToString());
            MessageBox.Show($"Checklist summary for {_selectedRecord.FullName} copied to clipboard.", "Copied", MessageBoxButton.OK, MessageBoxImage.Information);
        }


        private string? BuildPreFlightWarning(PersonnelRecord record, string actionLabel)
        {
            var missingFields = new List<string>();
            if (string.IsNullOrWhiteSpace(record.DODID)) missingFields.Add("Employee ID");
            if (string.IsNullOrWhiteSpace(record.Role)) missingFields.Add("Role/Position");
            if (string.IsNullOrWhiteSpace(record.Supervisor)) missingFields.Add("Supervisor");
            if (string.IsNullOrWhiteSpace(record.Email)) missingFields.Add("Email");

            string rawPct = (record.Completion ?? "0").Replace("%", "").Trim();
            double.TryParse(rawPct, out double pct);

            if (missingFields.Count == 0 && pct >= 100)
                return null;

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"Pre-flight check before {actionLabel} for {record.FullName}:");
            sb.AppendLine();

            if (missingFields.Count > 0)
            {
                sb.AppendLine($"• Missing fields: {string.Join(", ", missingFields)}");
            }

            if (pct < 100)
            {
                sb.AppendLine($"• Checklist completion: {pct}%");
            }

            sb.AppendLine();
            sb.Append("Continue anyway?");
            return sb.ToString();
        }


        private string BuildMissingTasksEmailSection(
            PersonnelRecord record,
            string role,
            string processingType,
            bool includeRenewalTicket)
        {
            string effectiveProcType = string.IsNullOrWhiteSpace(processingType)
                ? "In-Processing"
                : processingType.Trim();

            var completedList = effectiveProcType.Equals("Out-Processing", StringComparison.OrdinalIgnoreCase)
                ? (record.OutProcessingCompletedTasks ?? new List<string>())
                : (record.InProcessingCompletedTasks ?? new List<string>());

            var completedSet = new HashSet<string>(completedList, StringComparer.OrdinalIgnoreCase);

            var allNipr = _checklistService.GetEffectiveTasks(record, 0, role, effectiveProcType, includeRenewalTicket);
            var allCompany = _checklistService.GetEffectiveTasks(record, 1, role, effectiveProcType, includeRenewalTicket);
            var allRole = _checklistService.GetEffectiveTasks(record, 2, role, effectiveProcType, includeRenewalTicket);

            var missingNipr = allNipr.Where(t => !completedSet.Contains(t)).ToList();
            var missingCompany = allCompany.Where(t => !completedSet.Contains(t)).ToList();
            var missingRole = allRole.Where(t => !completedSet.Contains(t)).ToList();

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("--- UNCOMPLETED ITEMS ---");
            sb.AppendLine();

            if (missingNipr.Count > 0)
            {
                sb.AppendLine("[NIPR Checklist]");
                foreach (var task in missingNipr) sb.AppendLine($"  - [ ] {task}");
                sb.AppendLine();
            }

            if (missingCompany.Count > 0)
            {
                sb.AppendLine("[Initial Processing Checklist]");
                foreach (var task in missingCompany) sb.AppendLine($"  - [ ] {task}");
                sb.AppendLine();
            }

            if (missingRole.Count > 0)
            {
                sb.AppendLine("[GIS / Role Checklist]");
                foreach (var task in missingRole) sb.AppendLine($"  - [ ] {task}");
                sb.AppendLine();
            }

            if (missingNipr.Count == 0 && missingCompany.Count == 0 && missingRole.Count == 0)
            {
                sb.AppendLine("All checklists are fully completed!");
                sb.AppendLine();
            }

            return sb.ToString();
        }

        private void BtnSendEmail_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a personnel record first.", "No Record Selected", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string personnelName = string.IsNullOrWhiteSpace(_selectedRecord.FullName)
                ? "Personnel Member"
                : _selectedRecord.FullName.Trim();
            string personnelEmail = TxtEmail?.Text?.Trim() ?? _selectedRecord.Email?.Trim() ?? string.Empty;
            string supervisorName = TxtSupervisor?.Text?.Trim() ?? _selectedRecord.Supervisor?.Trim() ?? string.Empty;
            string role = GetEffectiveRole(_selectedRecord);
            string processingType = GetEffectiveProcessingType(_selectedRecord);
            bool isOutProcessing = processingType.Equals("Out-Processing", StringComparison.OrdinalIgnoreCase);

            var ctrInfo = CheckContractorExpiration(_selectedRecord);
            bool isContractor = ctrInfo.IsSubContractor;
            bool needsRenewal = ctrInfo.NeedsRenewal;
            string expirationDetail = ctrInfo.DaysRemaining < 0
                ? $"Expired ({Math.Abs(ctrInfo.DaysRemaining)} day(s) ago)"
                : $"{ctrInfo.DaysRemaining} day(s) remaining";

            // 1. Template Selection Dialog (smart-defaulted to the record's state)
            string selectedTemplate = "Status Update";
            {
                var templateDlg = new Window
                {
                    Title = "Select Email Template",
                    Width = 400,
                    Height = 255,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Owner = this,
                    ResizeMode = ResizeMode.NoResize
                };

                var tPanel = new StackPanel { Margin = new Thickness(15) };
                tPanel.Children.Add(new TextBlock
                {
                    Text = $"Choose email template for {personnelName}:",
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, 0, 0, 10)
                });

                int completionPct = 0;
                if (!string.IsNullOrWhiteSpace(_selectedRecord.Completion))
                {
                    string cleanedPct = _selectedRecord.Completion.Trim().TrimEnd('%').Trim();
                    int.TryParse(cleanedPct, out completionPct);
                }

                var rbWelcome = new RadioButton
                {
                    Content = "In-Processing Welcome & Action Items",
                    IsChecked = !isOutProcessing && !needsRenewal && completionPct == 0,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var rbStatus = new RadioButton
                {
                    Content = "Checklist Status Update",
                    IsChecked = !isOutProcessing && !needsRenewal && completionPct > 0,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var rbOutProc = new RadioButton
                {
                    Content = "Out-Processing / Offboarding Notice",
                    IsChecked = isOutProcessing && !needsRenewal,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var rbExpiration = new RadioButton
                {
                    Content = "Contractor Expiration Notice",
                    IsChecked = needsRenewal,
                    IsEnabled = isContractor,
                    Margin = new Thickness(0, 0, 0, 14)
                };

                tPanel.Children.Add(rbWelcome);
                tPanel.Children.Add(rbStatus);
                tPanel.Children.Add(rbOutProc);
                tPanel.Children.Add(rbExpiration);

                var tBtnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                var tBtnOk = new Button { Content = "Next", Width = 80, Height = 26, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
                var tBtnCancel = new Button { Content = "Cancel", Width = 80, Height = 26, IsCancel = true };

                bool templateConfirmed = false;
                tBtnOk.Click += (_, _) =>
                {
                    if (rbWelcome.IsChecked == true) selectedTemplate = "In-Processing Welcome";
                    else if (rbOutProc.IsChecked == true) selectedTemplate = "Out-Processing Notice";
                    else if (rbExpiration.IsChecked == true) selectedTemplate = "Contractor Expiration";
                    else selectedTemplate = "Status Update";

                    templateConfirmed = true;
                    templateDlg.Close();
                };
                tBtnCancel.Click += (_, _) => templateDlg.Close();

                tBtnPanel.Children.Add(tBtnOk);
                tBtnPanel.Children.Add(tBtnCancel);
                tPanel.Children.Add(tBtnPanel);

                templateDlg.Content = tPanel;
                templateDlg.ShowDialog();

                if (!templateConfirmed) return;
            }

            // 2. Supervisor Email Prompt (if not already an email address)
            string supervisorEmail = supervisorName.Contains("@") ? supervisorName : string.Empty;

            if (string.IsNullOrWhiteSpace(supervisorEmail))
            {
                var supEmailDlg = new Window
                {
                    Title = "Supervisor Email Required",
                    Width = 360,
                    Height = 165,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Owner = this,
                    ResizeMode = ResizeMode.NoResize
                };

                var panel = new StackPanel { Margin = new Thickness(15) };
                string promptLabel = string.IsNullOrWhiteSpace(supervisorName)
                    ? "Enter Supervisor's Email:"
                    : $"Enter Supervisor's ({supervisorName}) Email:";
                panel.Children.Add(new TextBlock { Text = promptLabel, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) });

                var txtSupEmail = new TextBox { Height = 26, Margin = new Thickness(0, 0, 0, 14) };
                panel.Children.Add(txtSupEmail);

                var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                var btnOk = new Button { Content = "Continue", Width = 80, Height = 26, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
                var btnCancel = new Button { Content = "Cancel", Width = 80, Height = 26, IsCancel = true };

                bool confirmed = false;
                btnOk.Click += (_, _) => { confirmed = true; supEmailDlg.Close(); };
                btnCancel.Click += (_, _) => { supEmailDlg.Close(); };

                btnPanel.Children.Add(btnOk);
                btnPanel.Children.Add(btnCancel);
                panel.Children.Add(btnPanel);

                supEmailDlg.Content = panel;
                supEmailDlg.ShowDialog();

                if (!confirmed) return;
                supervisorEmail = txtSupEmail.Text.Trim();
            }

            if (string.IsNullOrWhiteSpace(supervisorEmail) && string.IsNullOrWhiteSpace(personnelEmail))
            {
                MessageBox.Show("Please provide at least a supervisor or personnel email address.", "Missing Recipient", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 3. Build Subject & Body for the Selected Template
            string effectiveProcType = selectedTemplate == "Out-Processing Notice"
                ? "Out-Processing"
                : (selectedTemplate == "In-Processing Welcome" ? "In-Processing" : processingType);
            bool includeRenewalTicket = isContractor && needsRenewal;

            string greetingName = string.IsNullOrWhiteSpace(supervisorName) || supervisorName.Contains("@")
                ? "Supervisor"
                : supervisorName;
            string displayRole = string.IsNullOrWhiteSpace(role) ? "N/A" : role;
            string startDateText = DpStartDate?.SelectedDate?.ToString("yyyy-MM-dd")
                ?? (!string.IsNullOrWhiteSpace(_selectedRecord.StartDate) ? _selectedRecord.StartDate : "Not specified");
            string endDateText = DpEndDate?.SelectedDate?.ToString("yyyy-MM-dd")
                ?? (!string.IsNullOrWhiteSpace(_selectedRecord.EndDate) ? _selectedRecord.EndDate : "Not specified");

            string emailSubject = selectedTemplate switch
            {
                "In-Processing Welcome" => $"Welcome & In-Processing Checklist: {personnelName} ({displayRole})",
                "Out-Processing Notice" => $"Out-Processing & Clearance Checklist: {personnelName} ({displayRole})",
                "Contractor Expiration" => $"Contractor Account Expiration Notice: {personnelName}",
                _ => $"Personnel Processing Status: {personnelName} ({effectiveProcType})"
            };

            var bodyBuilder = new System.Text.StringBuilder();
            bodyBuilder.AppendLine($"Hello {greetingName},");
            bodyBuilder.AppendLine();

            switch (selectedTemplate)
            {
                case "In-Processing Welcome":
                    bodyBuilder.AppendLine($"Welcome aboard to {personnelName}, joining in the role of {displayRole} (Start Date: {startDateText}).");
                    bodyBuilder.AppendLine("Below are the initial in-processing checklist items required to complete onboarding and account provisioning:");
                    bodyBuilder.AppendLine();
                    break;

                case "Out-Processing Notice":
                    bodyBuilder.AppendLine($"This is an out-processing notification for {personnelName} (Role: {displayRole}, Departure/End Date: {endDateText}).");
                    bodyBuilder.AppendLine($"Current Out-Processing Progress: {_selectedRecord.Completion}");
                    bodyBuilder.AppendLine("Please ensure all equipment turn-in, account revocation, and final sign-off items below are completed prior to departure:");
                    bodyBuilder.AppendLine();
                    break;

                case "Contractor Expiration":
                    bodyBuilder.AppendLine($"This is a notice regarding upcoming/current account or contract expiration for {personnelName} (Role: {displayRole}).");
                    bodyBuilder.AppendLine($"End Date: {endDateText}");
                    bodyBuilder.AppendLine($"Expiration Status: {expirationDetail}");
                    bodyBuilder.AppendLine($"Renewal Required: {(needsRenewal ? "Yes" : "No / Verify")}");
                    bodyBuilder.AppendLine($"Current Checklist Progress: {_selectedRecord.Completion}");
                    bodyBuilder.AppendLine();
                    bodyBuilder.AppendLine("Please confirm whether an extension/renewal is needed or if offboarding/account action should be initiated.");
                    bodyBuilder.AppendLine();
                    break;

                default:
                    bodyBuilder.AppendLine($"This is a status update regarding {effectiveProcType.ToLower()} for {personnelName} (Role: {displayRole}).");
                    bodyBuilder.AppendLine($"Current Progress: {_selectedRecord.Completion}%");
                    bodyBuilder.AppendLine();
                    break;
            }

            bodyBuilder.Append(BuildMissingTasksEmailSection(
                _selectedRecord,
                role,
                effectiveProcType,
                includeRenewalTicket));

            bodyBuilder.AppendLine("Regards,");
            bodyBuilder.AppendLine("Personnel Processing System");

            string rawBody = bodyBuilder.ToString();
            string encodedSubject = Uri.EscapeDataString(emailSubject);
            string encodedBody = Uri.EscapeDataString(rawBody);

            var queryParams = new List<string>();
            if (!string.IsNullOrWhiteSpace(personnelEmail))
            {
                queryParams.Add($"cc={Uri.EscapeDataString(personnelEmail)}");
            }
            queryParams.Add($"subject={encodedSubject}");
            queryParams.Add($"body={encodedBody}");

            string toAddress = string.IsNullOrWhiteSpace(supervisorEmail)
                ? string.Empty
                : Uri.EscapeDataString(supervisorEmail);

            string mailtoUrl = $"mailto:{toAddress}?{string.Join("&", queryParams)}";

            if (mailtoUrl.Length > 2000)
            {
                var result = MessageBox.Show(
                    "The checklist summary is quite long and some email clients may cut off long mailto links.\n\nWould you like to copy the full email body to your clipboard before launching your mail client?",
                    "Long Email Body",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Cancel) return;
                if (result == MessageBoxResult.Yes)
                {
                    Clipboard.SetText(rawBody);
                }
            }

            try
            {
                Process.Start(new ProcessStartInfo(mailtoUrl) { UseShellExecute = true });
                SyncAuditServiceToActiveDatabase();
                _auditService?.LogAction("EMAIL_DRAFT_LAUNCHED", $"Launched '{selectedTemplate}' email for '{personnelName}' to '{supervisorEmail}'");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not launch default mail client: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private string? GetActiveDatabaseDirectory()
        {
            string? csvPath = _service?.CurrentCsvPath;
            return !string.IsNullOrWhiteSpace(csvPath)
                ? Path.GetDirectoryName(csvPath)
                : null;
        }

        private void BtnGeneratePdf_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select or save a personnel record first.", "Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 1. Prompt user for GMS / M&E / Austability / ECOPS choices
            var options = PromptForChecklistOptions();
            if (options == null) return; // User cancelled

            try
            {
                SyncFormToRecord();

                string? preFlightWarning = BuildPreFlightWarning(_selectedRecord, "generating the checklist PDF");
                if (preFlightWarning != null)
                {
                    var warnResult = MessageBox.Show(
                        preFlightWarning,
                        "PDF Pre-Flight Check",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (warnResult != MessageBoxResult.Yes) return;
                }

                SyncAuditServiceToActiveDatabase();

                string? activeDbDir = GetActiveDatabaseDirectory();

                var pdfService = new PersonnelApp.Services.PdfAutomationService(activeDbDir);
                string signer = string.IsNullOrWhiteSpace(_selectedRecord.Supervisor) ? "Reviewing Official" : _selectedRecord.Supervisor.Trim();

                // 2. Generate PDF passing ALL 6 required arguments
                string outputPath = pdfService.GenerateCompletedChecklist(
                    _selectedRecord,
                    signer,
                    options.Value.isGms,
                    options.Value.isMe,
                    options.Value.isAustability,
                    options.Value.isEcops
                );

                _auditService?.LogAction("PDF_GENERATED", $"Generated checklist PDF for '{_selectedRecord.FullName}' at '{outputPath}'.");

                MessageBox.Show($"Checklist PDF successfully generated!\n{outputPath}", "Success", MessageBoxButton.OK, MessageBoxImage.Information);

                // Open in PDF-XChange or default viewer
                if (File.Exists(outputPath))
                {
                    Process.Start(new ProcessStartInfo { FileName = outputPath, UseShellExecute = true });
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error generating PDF: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private (bool isGms, bool isMe, bool isAustability, bool isEcops)? PromptForChecklistOptions()
        {
            Window dialog = new Window
            {
                Title = "Select Contract Categories",
                Width = 320,
                Height = 260,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize
            };

            StackPanel panel = new StackPanel { Margin = new Thickness(15) };
            panel.Children.Add(new TextBlock { Text = "Select applicable categories for this checklist:", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 10) });

            CheckBox chkGms = new CheckBox { Content = "Contract Review (GMS)", Margin = new Thickness(0, 4, 0, 4) };
            CheckBox chkMe = new CheckBox { Content = "M&E", Margin = new Thickness(0, 4, 0, 4) };
            CheckBox chkAustability = new CheckBox { Content = "Austability", Margin = new Thickness(0, 4, 0, 4) };
            CheckBox chkEcops = new CheckBox { Content = "ECOPS", Margin = new Thickness(0, 4, 0, 15) };

            panel.Children.Add(chkGms);
            panel.Children.Add(chkMe);
            panel.Children.Add(chkAustability);
            panel.Children.Add(chkEcops);

            StackPanel btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button btnOk = new Button { Content = "Generate", Width = 75, Height = 26, Margin = new Thickness(0, 0, 10, 0), IsDefault = true };
            Button btnCancel = new Button { Content = "Cancel", Width = 75, Height = 26, IsCancel = true };

            bool confirmed = false;
            btnOk.Click += (s, args) => { confirmed = true; dialog.Close(); };
            btnCancel.Click += (s, args) => { dialog.Close(); };

            btnPanel.Children.Add(btnOk);
            btnPanel.Children.Add(btnCancel);
            panel.Children.Add(btnPanel);

            dialog.Content = panel;
            dialog.ShowDialog();

            if (!confirmed) return null;

            return (chkGms.IsChecked == true, chkMe.IsChecked == true, chkAustability.IsChecked == true, chkEcops.IsChecked == true);
        }

        private void UpdateContractorTrackerUI()
        {
            if (CtrAlertBorder == null || TxtCtrAlertDetails == null) return;

            var (isContractor, daysRemaining, needsRenewal) = CheckContractorExpiration(_selectedRecord);

            if (!isContractor)
            {
                CtrAlertBorder.Visibility = Visibility.Collapsed;
                return;
            }

            CtrAlertBorder.Visibility = Visibility.Visible;

            if (daysRemaining < 0)
            {
                CtrAlertBorder.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 215, 218)); // Soft red
                TxtCtrAlertTitle.Text = "🚨 Contractor Account EXPIRED";
                TxtCtrAlertDetails.Text = $"Account expired {Math.Abs(daysRemaining)} days ago. A renewal ticket MUST be submitted immediately.";
            }
            else if (needsRenewal)
            {
                CtrAlertBorder.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 243, 205)); // Soft yellow
                TxtCtrAlertTitle.Text = "⚠️ Contractor Renewal Required Soon";
                TxtCtrAlertDetails.Text = $"Account expires in {daysRemaining} days. Submit a ticket for email/computer continuation.";
            }
            else
            {
                CtrAlertBorder.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(212, 237, 218)); // Soft green
                TxtCtrAlertTitle.Text = "✅ Contractor Status Active";
                TxtCtrAlertDetails.Text = $"Account is active. {daysRemaining} days remaining until the 6-month renewal checkpoint.";
            }
        }

        private void ClearFormFields()
        {
            _isUpdatingUI = true;
            _selectedRecord = null;
            if (TxtRecordId != null) TxtRecordId.Clear();
            if (TxtFirstName != null) TxtFirstName.Clear();
            if (TxtLastName != null) TxtLastName.Clear();
            if (TxtRole != null) TxtRole.Clear();
            if (TxtDodId != null) TxtDodId.Clear();
            if (TxtSupervisor != null) TxtSupervisor.Clear();
            if (TxtEmail != null) TxtEmail.Clear();
            if (TxtPhone != null) TxtPhone.Clear();
            if (TxtNotes != null) TxtNotes.Clear();
            if (TxtStatusNotes != null) TxtStatusNotes.Clear();
            if (DpStartDate != null) DpStartDate.SelectedDate = DateTime.Now;
            if (DpEndDate != null) DpEndDate.SelectedDate = null;
            if (CtrAlertBorder != null) CtrAlertBorder.Visibility = Visibility.Collapsed;
            _isUpdatingUI = false;
        }

        private void DpEndDate_SelectedDateChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializedUI && !_isUpdatingUI && _selectedRecord != null)
            {
                if (DpEndDate.SelectedDate.HasValue)
                {
                    _selectedRecord.EndDate = DpEndDate.SelectedDate.Value.ToString("dd-MMM-yyyy");
                }
                else
                {
                    _selectedRecord.EndDate = string.Empty;
                }
                _service.SaveRecords(_allRecords.ToList());
            }
        }

        private void HandleDocumentUpload()
        {
            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select or save a personnel record before uploading documents.", "Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var openDlg = new OpenFileDialog
            {
                Title = $"Select Document to Upload for {_selectedRecord.FullName}",
                Multiselect = false
            };

            if (openDlg.ShowDialog() == true)
            {
                try
                {
                    string personDir = GetPersonnelAttachmentDirectory(_selectedRecord, createIfMissing: true);
                    string fileName = Path.GetFileName(openDlg.FileName);
                    string destinationPath = Path.Combine(personDir, fileName);

                    File.Copy(openDlg.FileName, destinationPath, true);
                    _selectedRecord.AttachmentFolder = personDir;

                    _service.SaveRecords(_allRecords.ToList());
                    MessageBox.Show($"Document successfully uploaded and saved to:\n{destinationPath}", "Upload Success", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Could not upload document: {ex.Message}", "Upload Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void LoadAllRecordsIntoGrid()
        {
            if (PersonnelDataGrid != null && _allRecords != null)
            {
                PersonnelDataGrid.ItemsSource = _allRecords.ToList();
            }
        }

        private void CmbPersonnelType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingUI || _selectedRecord == null) return;
            if (CmbPersonnelType.SelectedItem is ComboBoxItem item)
            {
                _selectedRecord.PersonnelType = item.Content?.ToString() ?? string.Empty;
                UpdateContractorTrackerUI();
                RebuildChecklistUI();
                _service.SaveRecords(_allRecords.ToList());
            }
        }

        private void CmbProcessingType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingUI) return;

            if (_selectedRecord != null && CmbProcessingType.SelectedItem is ComboBoxItem item)
            {
                _selectedRecord.ProcessingType = item.Content?.ToString() ?? "In-Processing";
                _service.SaveRecords(_allRecords.ToList());
            }

            RebuildChecklistUI();
        }

        private void DpStartDate_SelectedDateChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingUI || _selectedRecord == null) return;
            if (DpStartDate.SelectedDate.HasValue)
            {
                _selectedRecord.StartDate = DpStartDate.SelectedDate.Value.ToString("dd-MMM-yyyy");
                _service.SaveRecords(_allRecords.ToList());
                UpdateContractorTrackerUI();
            }
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            // Check if the user has active text entered in the form fields
            bool hasUnsavedInput = !string.IsNullOrWhiteSpace(TxtFirstName?.Text) ||
                                   !string.IsNullOrWhiteSpace(TxtLastName?.Text) ||
                                   !string.IsNullOrWhiteSpace(TxtRole?.Text) ||
                                   !string.IsNullOrWhiteSpace(TxtDodId?.Text);

            // If they were working on a record (either selected or typing new info) and haven't saved
            if (_selectedRecord != null || hasUnsavedInput)
            {
                var saveResult = MessageBox.Show(
                    "You have active information in the form. Would you like to save your current changes before creating a new record?",
                    "Unsaved Changes",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question
                );

                if (saveResult == MessageBoxResult.Yes)
                {
                    SyncFormToRecord();

                    if (_selectedRecord != null)
                    {
                        var dupes = _workflowService.FindPotentialDuplicates(
                            _allRecords,
                            _selectedRecord.DODID,
                            _selectedRecord.FirstName,
                            _selectedRecord.LastName,
                            excludeRecordId: _selectedRecord.RecordID);

                        if (dupes.Count > 0)
                        {
                            string matchSummary = string.Join(
                                "\n",
                                dupes.Take(5).Select(d => $"• #{d.RecordID}: {d.FullName} (ID: {d.DODID}, {d.ProcessingType}, Archived: {d.IsArchived})"));

                            var proceed = MessageBox.Show(
                                $"Potential duplicate record(s) found:\n\n{matchSummary}\n\nSave this record anyway?",
                                "Duplicate Warning",
                                MessageBoxButton.YesNo,
                                MessageBoxImage.Warning);

                            if (proceed != MessageBoxResult.Yes)
                                return;
                        }

                        if (!SaveAllRecordsSafely())
                            return;

                        ApplyFilter();
                    }
                }
                else if (saveResult == MessageBoxResult.Cancel)
                {
                    // User cancelled the action entirely
                    return;
                }
            }

            // --- CLEAR COLUMNS 1 & 2 COMPLETELY ---
            _isUpdatingUI = true;
            _selectedRecord = null; // Unbinds active record reference

            // 1. Clear Column 1: Personnel Information Form
            if (TxtRecordId != null) TxtRecordId.Text = "Auto-Generated (New)";
            if (TxtFirstName != null) TxtFirstName.Clear();
            if (TxtLastName != null) TxtLastName.Clear();
            if (TxtRole != null) TxtRole.Clear();
            if (TxtDodId != null) TxtDodId.Clear();
            if (TxtSupervisor != null) TxtSupervisor.Clear();
            if (TxtEmail != null) TxtEmail.Clear();
            if (TxtPhone != null) TxtPhone.Clear();
            if (TxtNotes != null) TxtNotes.Clear();
            if (TxtStatusNotes != null) TxtStatusNotes.Clear();
            if (DpStartDate != null) DpStartDate.SelectedDate = DateTime.Now;
            if (DpEndDate != null) DpEndDate.SelectedDate = null;
            if (CmbPersonnelType != null && CmbPersonnelType.Items.Count > 0) CmbPersonnelType.SelectedIndex = 0;
            if (CmbProcessingType != null && CmbProcessingType.Items.Count > 0) CmbProcessingType.SelectedIndex = 0;

            // 2. Clear Column 2: Checklist Dashboard, Filters & Expiration Banner
            if (CtrAlertBorder != null) CtrAlertBorder.Visibility = Visibility.Collapsed;
            if (CmbChecklistSelector != null && CmbChecklistSelector.Items.Count > 0) CmbChecklistSelector.SelectedIndex = 1; // Default to Company Checklist
            if (TxtChecklistSearch != null) TxtChecklistSearch.Clear();
            if (BtnIncompleteTasksOnly != null) BtnIncompleteTasksOnly.IsChecked = false;
            if (PbProgress != null) PbProgress.Value = 0;
            if (TxtProgressPercent != null) TxtProgressPercent.Text = "0% Completed";

            if (TasksStackPanel != null)
            {
                TasksStackPanel.Children.Clear(); // Completely wipe the checklist UI checkboxes
            }

            _isUpdatingUI = false;

            MessageBox.Show("Form cleared. Ready for a new record.", "New Record", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void TxtNotes_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isUpdatingUI || _selectedRecord == null) return;
            _selectedRecord.Notes = TxtNotes.Text;
            _service.SaveRecords(_allRecords.ToList());
        }

        private void BtnUploadDoc_Click(object sender, RoutedEventArgs e)
        {
            HandleDocumentUpload();
        }

        private void PersonnelDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (PersonnelDataGrid.SelectedItem is PersonnelRecord selected)
            {
                LoadRecordIntoForm(selected);
                UpdateContractorTrackerUI();
            }
        }

        private void PersonnelDataGrid_LoadingRow(object? sender, DataGridRowEventArgs e)
        {
            if (e.Row.Item is not PersonnelRecord record) return;

            var stalledCol = PersonnelDataGrid.Columns
                .OfType<DataGridTextColumn>()
                .FirstOrDefault(c => c.Header?.ToString() == "Aging / Stalled");

            if (stalledCol != null && stalledCol.GetCellContent(e.Row) is TextBlock cellText)
            {
                cellText.Text = _reportingService.GetStalledBadgeText(record, 14);
                bool isStalled = _reportingService.IsRecordStalled(record, 14);
                cellText.FontWeight = isStalled ? FontWeights.Bold : FontWeights.Normal;
                cellText.Foreground = isStalled ? Brushes.Firebrick : Brushes.DimGray;
            }
        }


        private void BtnOpenInForm_Click(object sender, RoutedEventArgs e)
        {
            if (PersonnelDataGrid?.SelectedItem is not PersonnelRecord selected)
            {
                MessageBox.Show("Please select a personnel record first.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            LoadRecordIntoForm(selected);
            UpdateContractorTrackerUI();

            if (MainTabs != null)
            {
                MainTabs.SelectedIndex = 0;
            }
        }

        private void BtnRefreshRecords_Click(object sender, RoutedEventArgs e)
        {
            ApplyFilter();
        }

        private void BtnClearChecklist_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a personnel record first.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            int selectedIndex = CmbChecklistSelector?.SelectedIndex ?? 0;
            string checklistName = selectedIndex switch
            {
                0 => "NIPR Checklist",
                1 => "Initial Processing Checklist",
                _ => "GIS Checklist"
            };

            string processingType = GetEffectiveProcessingType(_selectedRecord);
            bool isOut = string.Equals(processingType, "Out-Processing", StringComparison.OrdinalIgnoreCase);

            var clearWindow = new Window
            {
                Title = "Clear Checklist Checkmarks",
                Width = 400,
                Height = 230,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize
            };

            var grid = new Grid { Margin = new Thickness(16) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var lblHeader = new TextBlock
            {
                Text = $"Clear completed checkmarks for {_selectedRecord.FullName ?? "this record"} ({processingType}):",
                FontWeight = FontWeights.Bold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            };
            Grid.SetRow(lblHeader, 0);
            grid.Children.Add(lblHeader);

            var optionsPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var rbCurrentOnly = new RadioButton
            {
                Content = $"Only clear {checklistName} (current tab)",
                IsChecked = true,
                Margin = new Thickness(0, 0, 0, 8)
            };
            var rbAllChecklists = new RadioButton
            {
                Content = "Clear ALL checklists (NIPR, Initial, and GIS)"
            };
            optionsPanel.Children.Add(rbCurrentOnly);
            optionsPanel.Children.Add(rbAllChecklists);
            Grid.SetRow(optionsPanel, 1);
            grid.Children.Add(optionsPanel);

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };
            var btnConfirm = new Button
            {
                Content = "Clear",
                Width = 80,
                Height = 28,
                Margin = new Thickness(0, 0, 8, 0),
                IsDefault = true,
                Background = new SolidColorBrush(Color.FromRgb(248, 215, 218))
            };
            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 80,
                Height = 28,
                IsCancel = true
            };

            bool confirmed = false;
            btnConfirm.Click += (_, _) => { confirmed = true; clearWindow.Close(); };
            btnCancel.Click += (_, _) => { clearWindow.Close(); };

            buttonPanel.Children.Add(btnConfirm);
            buttonPanel.Children.Add(btnCancel);
            Grid.SetRow(buttonPanel, 2);
            grid.Children.Add(buttonPanel);

            clearWindow.Content = grid;
            clearWindow.ShowDialog();

            if (!confirmed) return;

            var completedList = isOut
                ? (_selectedRecord.OutProcessingCompletedTasks ??= new List<string>())
                : (_selectedRecord.InProcessingCompletedTasks ??= new List<string>());

            if (rbAllChecklists.IsChecked == true)
            {
                completedList.Clear();
            }
            else
            {
                string role = GetEffectiveRole(_selectedRecord);
                bool includeRenewal = ShouldIncludeRenewalTicket(_selectedRecord);

                var activeTabTasks = _checklistService.GetEffectiveTasks(
                    _selectedRecord,
                    selectedIndex,
                    role,
                    processingType,
                    includeRenewal
                );

                completedList.RemoveAll(done =>
                    activeTabTasks.Any(t => string.Equals(t, done, StringComparison.OrdinalIgnoreCase)));
            }

            _service.SaveRecords(_allRecords.ToList());
            RefreshSelectedRecordReference();
            RebuildChecklistUI();
            UpdateProgress();
        }

        private void BtnArchiveSelectedRecords_Click(object sender, RoutedEventArgs e)
        {
            if (PersonnelDataGrid == null || PersonnelDataGrid.SelectedItems.Count == 0)
            {
                MessageBox.Show("Please select one or more records from the list to archive.", "Selection Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var selectedRecords = PersonnelDataGrid.SelectedItems.Cast<PersonnelRecord>().ToList();

            var result = MessageBox.Show(
                $"Are you sure you want to archive {selectedRecords.Count} selected record(s)?",
                "Confirm Bulk Archive",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                string timestamp = DateTime.Now.ToString("dd-MMM-yyyy");

                foreach (var record in selectedRecords)
                {
                    record.IsArchived = true;
                    record.DateSaved = timestamp; // Starts the 6-month PII retention clock
                    record.StatusNotes = string.IsNullOrEmpty(record.StatusNotes)
                        ? $"[System] Archived on {timestamp}."
                        : $"{record.StatusNotes} | [System] Archived on {timestamp}.";
                }

                // Clear the active form if the currently loaded record was just archived
                if (_selectedRecord != null && selectedRecords.Contains(_selectedRecord))
                {
                    _selectedRecord = null;
                    ClearFormFields();
                }

                _service.SaveRecords(_allRecords.ToList());
                RefreshAllViews();

                MessageBox.Show($"{selectedRecords.Count} record(s) moved to the Archive tab.", "Archived", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void BtnArchiveRecord_Click(object sender, RoutedEventArgs e)
        {
            if (PersonnelDataGrid == null || PersonnelDataGrid.SelectedItem is not PersonnelRecord selectedRecord)
            {
                MessageBox.Show("Please select a record from the list to archive.", "Selection Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var result = MessageBox.Show(
                $"Are you sure you want to archive {selectedRecord.FullName}?",
                "Confirm Archive",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                string timestamp = DateTime.Now.ToString("dd-MMM-yyyy");
                selectedRecord.IsArchived = true;
                selectedRecord.DateSaved = timestamp; // Starts the 6-month PII retention clock
                selectedRecord.StatusNotes = string.IsNullOrEmpty(selectedRecord.StatusNotes)
                    ? $"[System] Archived on {timestamp}."
                    : $"{selectedRecord.StatusNotes} | [System] Archived on {timestamp}.";

                // Clear the form if the archived record was currently loaded
                if (_selectedRecord == selectedRecord)
                {
                    _selectedRecord = null;
                    ClearFormFields();
                }

                _service.SaveRecords(_allRecords.ToList());
                RefreshAllViews();

                MessageBox.Show($"{selectedRecord.FullName} has been moved to the Archive tab.", "Archived", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void BtnCleanExpiredFiles_Click(object sender, RoutedEventArgs e)
        {
            var expiredRecords = GetExpiredOutProcessedRecords(180);

            var result = MessageBox.Show(
                $"This will permanently delete local PII attachment folders for out-processed personnel archived for 6 months (180 days) or longer ({expiredRecords.Count} matching record(s) found).\n\nDo you want to proceed?",
                "Confirm PII Retention Purge",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result == MessageBoxResult.Yes)
            {
                int purgedCount = PurgeExpiredAttachmentFolders(expiredRecords);
                LoadArchiveGrid();
                MessageBox.Show($"PII cleanup complete. {purgedCount} record(s) processed.", "Purge Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void BtnUnarchiveRecord_Click(object sender, RoutedEventArgs e)
        {
            if (ArchiveDataGrid == null || ArchiveDataGrid.SelectedItems.Count == 0)
            {
                MessageBox.Show("Please select one or more records from the archive table to restore.", "Selection Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var selectedRecords = ArchiveDataGrid.SelectedItems.Cast<PersonnelRecord>().ToList();

            var result = MessageBox.Show(
                $"Are you sure you want to restore {selectedRecords.Count} selected record(s) back to active status?",
                "Confirm Restore",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                string timestamp = DateTime.Now.ToString("dd-MMM-yyyy");

                foreach (var record in selectedRecords)
                {
                    record.IsArchived = false;
                    record.StatusNotes = string.IsNullOrEmpty(record.StatusNotes)
                        ? $"[System] Restored from archive on {timestamp}."
                        : $"{record.StatusNotes} | [System] Restored from archive on {timestamp}.";
                }

                _service.SaveRecords(_allRecords.ToList());
                RefreshAllViews();

                MessageBox.Show($"{selectedRecords.Count} record(s) successfully restored to the active dashboard.", "Restored", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void ApplyArchiveFilter()
        {
            if (ArchiveDataGrid == null || CmbArchiveSearchField == null || _allRecords == null) return;

            string searchField = (CmbArchiveSearchField.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Last Name";
            string searchText = TxtArchiveSearchBox?.Text?.Trim().ToLower() ?? string.Empty;

            // Start with all archived records
            var query = _allRecords.AsEnumerable().Where(r => r.IsArchived);

            if (!string.IsNullOrEmpty(searchText))
            {
                query = searchField switch
                {
                    "RecordID #" => query.Where(r => r.RecordID.ToString().Contains(searchText)),
                    "Last Name" => query.Where(r => !string.IsNullOrEmpty(r.LastName) && r.LastName.ToLower().Contains(searchText)),
                    "First Name" => query.Where(r => !string.IsNullOrEmpty(r.FirstName) && r.FirstName.ToLower().Contains(searchText)),
                    "Personnel Type" => query.Where(r => !string.IsNullOrEmpty(r.PersonnelType) && r.PersonnelType.ToLower().Contains(searchText)),
                    "Start Date" => query.Where(r => !string.IsNullOrEmpty(r.StartDate) && r.StartDate.ToLower().Contains(searchText)),
                    "Role" => query.Where(r => !string.IsNullOrEmpty(r.Role) && r.Role.ToLower().Contains(searchText)),
                    "Supervisor" => query.Where(r => !string.IsNullOrEmpty(r.Supervisor) && r.Supervisor.ToLower().Contains(searchText)),
                    _ => query.Where(r => (!string.IsNullOrEmpty(r.LastName) && r.LastName.ToLower().Contains(searchText)) ||
                                        (!string.IsNullOrEmpty(r.FirstName) && r.FirstName.ToLower().Contains(searchText)))
                };
            }

            ArchiveDataGrid.ItemsSource = query.ToList();
        }

        private void TxtArchiveSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyArchiveFilter();
        }

        private void TxtArchiveSearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ApplyArchiveFilter();
            }
        }

        private void CmbArchiveSearchField_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ApplyArchiveFilter();
        }

        private void LoadArchiveGrid()
        {
            if (ArchiveDataGrid != null && _allRecords != null)
            {
                ApplyArchiveFilter();
            }
        }

        private void ArchiveDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Optional: Handle archived record selection here
        }

        private void MenuOpenCsv_Click(object sender, RoutedEventArgs e)
        {
            var openDlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*",
                Title = "Open Personnel Database"
            };

            if (openDlg.ShowDialog() == true)
            {
                string selectedPath = openDlg.FileName;

                try
                {
                    // 1. Re-initialize service with the chosen path
                    _service = new PersonnelService(selectedPath);

                    // 2. Load records into ObservableCollection correctly
                    var loadedList = _service.LoadRecords();
                    _allRecords = new ObservableCollection<PersonnelRecord>(loadedList);

                    _concurrencyService.RecordSnapshot(_service?.CurrentCsvPath);
                    _concurrencyService.AcquireLock(_service?.CurrentCsvPath, this);

                    // 3. Clear form and refresh views
                    _selectedRecord = null;
                    ClearFormFields();
                    RefreshAllViews(includeDatabaseStatus: true);

                    MessageBox.Show($"Successfully loaded database:\n{selectedPath}", "Database Switched", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to load the selected CSV file.\n\nError: {ex.Message}", "Load Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void DataGrid_AutoGeneratingColumn(object sender, DataGridAutoGeneratingColumnEventArgs e)
        {
            // Rename DODID to Employee ID cleanly
            if (e.PropertyName == "DODID")
            {
                e.Column.Header = "Employee ID";
            }
        }

        private void UpdateDatabaseStatusDisplay()
        {
            if (TxtActiveDatabase != null)
            {
                string displayName = string.IsNullOrWhiteSpace(_service?.CurrentCsvPath)
                    ? "Default"
                    : _service.CurrentCsvPath;
                TxtActiveDatabase.Text = $"Active Database: {displayName}";
            }
        }

        private void MenuNewCsv_Click(object sender, RoutedEventArgs e)
        {
            var saveDlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*",
                Title = "Create New Personnel CSV Database",
                FileName = "PersonnelRecords_New.csv"
            };

            if (saveDlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(saveDlg.FileName))
            {
                try
                {
                    _service = new PersonnelService(saveDlg.FileName);
                    SyncAuditServiceToActiveDatabase();

                    _allRecords = new ObservableCollection<PersonnelRecord>();
                    _service.SaveRecords(new List<PersonnelRecord>());

                    _selectedRecord = null;
                    ClearFormFields();
                    RefreshAllViews(includeDatabaseStatus: true);

                    _auditService?.LogAction("NEW_DATABASE_CREATED", $"Created new database at '{saveDlg.FileName}'");

                    MessageBox.Show($"Created new database:\n{saveDlg.FileName}", "New Database", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Could not create new database.\n\nError: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void MenuSaveAsCsv_Click(object sender, RoutedEventArgs e)
        {
            var saveDlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*",
                Title = "Save Personnel Database As",
                FileName = Path.GetFileName(_service?.CurrentCsvPath) ?? "PersonnelRecords.csv"
            };

            if (saveDlg.ShowDialog() == true)
            {
                try
                {
                    SyncFormToRecord();
                    _service = new PersonnelService(saveDlg.FileName);
                    _service.SaveRecords(_allRecords.ToList());

                    _concurrencyService.RecordSnapshot(_service?.CurrentCsvPath);
                    _concurrencyService.AcquireLock(_service?.CurrentCsvPath, this);

                    RefreshAllViews(includeDatabaseStatus: true);

                    MessageBox.Show($"Saved database to:\n{saveDlg.FileName}", "Saved As", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Could not save database.\n\nError: {ex.Message}", "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private List<PersonnelRecord> GetExpiredOutProcessedRecords(int retentionDays = 180)
        {
            if (_allRecords == null) return new List<PersonnelRecord>();

            return _allRecords
                .Where(r => r.IsArchived &&
                            string.Equals(r.ProcessingType, "Out-Processing", StringComparison.OrdinalIgnoreCase) &&
                            DateTime.TryParse(r.DateSaved, out DateTime savedDate) &&
                            (DateTime.Now - savedDate).TotalDays >= retentionDays)
                .ToList();
        }

        private int PurgeExpiredAttachmentFolders(IEnumerable<PersonnelRecord> targetRecords)
        {
            int deletedCount = 0;

            foreach (var record in targetRecords)
            {
                string personDir = GetPersonTaskAttachmentDirectory(record, createIfMissing: false);

                bool folderDeleted = false;
                if (Directory.Exists(personDir))
                {
                    try
                    {
                        Directory.Delete(personDir, true);
                        folderDeleted = true;
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Could not delete folder for {record.FullName}: {ex.Message}", "File Access Error", MessageBoxButton.OK, MessageBoxImage.Error);
                        continue;
                    }
                }

                bool hadAttachments = record.TaskAttachments != null && record.TaskAttachments.Count > 0;
                if (folderDeleted || hadAttachments)
                {
                    record.TaskAttachments?.Clear();
                    RedactRecordPii(record);

                    string purgeNote = $"[System] PII files purged & redacted on {DateTime.Now:dd-MMM-yyyy} (180-day retention).";
                    record.StatusNotes = string.IsNullOrWhiteSpace(record.StatusNotes)
                        ? purgeNote
                        : $"{record.StatusNotes} | {purgeNote}";
                    deletedCount++;
                }
            }

            if (deletedCount > 0)
            {
                _service.SaveRecords(_allRecords.ToList());
            }

            return deletedCount;
        }

        private static string SanitizeFolderToken(string? raw, string fallback = "Record")
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;

            char[] invalid = Path.GetInvalidFileNameChars();
            string cleaned = new string(raw.Trim().Where(c => !invalid.Contains(c)).ToArray())
                .TrimEnd('.', ' ');

            return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
        }

        private string GetTaskAttachmentsRootDirectory()
        {
            string root = Path.Combine(GetSharedDataFolder(), "TaskAttachments");
            Directory.CreateDirectory(root);
            return root;
        }

        private string GetPersonTaskAttachmentDirectory(PersonnelRecord record, bool createIfMissing = true)
        {
            string safeLast = SanitizeFolderToken(record.LastName, "UnknownLast");
            string safeFirst = SanitizeFolderToken(record.FirstName, "UnknownFirst");
            string personFolderName = $"{record.RecordID}_{safeLast}_{safeFirst}";
            string personDir = Path.Combine(GetTaskAttachmentsRootDirectory(), personFolderName);

            if (createIfMissing)
            {
                Directory.CreateDirectory(personDir);
            }

            return personDir;
        }

        private string GetPersonnelAttachmentDirectory(PersonnelRecord record, bool createIfMissing = true)
        {
            string baseDir = GetConfiguredSharePointRoot();

            if (string.IsNullOrWhiteSpace(baseDir) && createIfMissing)
            {
                string? chosenFolder = PromptForSharePointRoot();
                if (!string.IsNullOrWhiteSpace(chosenFolder))
                {
                    baseDir = chosenFolder.Trim();
                    _service?.SavePortalConfigSetting("SharePointAttachmentsRoot", baseDir);
                }
            }

            if (string.IsNullOrWhiteSpace(baseDir))
            {
                string sharedData = GetSharedDataFolder();
                baseDir = Path.Combine(sharedData, "Attachments");
            }

            string personDir = Path.Combine(baseDir, BuildPersonFolderName(record, includeFirstName: true));

            if (createIfMissing)
            {
                Directory.CreateDirectory(personDir);
            }

            return personDir;
        }

        private void BtnResetSharepointFilePath_Click(object sender, RoutedEventArgs e)
        {
            string currentRoot = GetConfiguredSharePointRoot();
            string currentDisplay = string.IsNullOrWhiteSpace(currentRoot)
                ? "(Not currently set)"
                : currentRoot;

            var choice = MessageBox.Show(
                $"Current SharePoint attachments folder:\n{currentDisplay}\n\n" +
                "Click YES to select a different folder now,\n" +
                "or click NO to clear the saved path and be prompted next time.",
                "Reset SharePoint Attachments Folder",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (choice == MessageBoxResult.Cancel)
            {
                return;
            }

            if (choice == MessageBoxResult.Yes)
            {
                string? chosenFolder = PromptForSharePointRoot(currentRoot);
                if (string.IsNullOrWhiteSpace(chosenFolder))
                {
                    return;
                }

                string normalizedFolder = chosenFolder.Trim();
                _service?.SavePortalConfigSetting("SharePointAttachmentsRoot", normalizedFolder);

                if (_selectedRecord != null)
                {
                    string newPersonDir = Path.Combine(
                        normalizedFolder,
                        BuildPersonFolderName(_selectedRecord, includeFirstName: true));

                    Directory.CreateDirectory(newPersonDir);
                    _selectedRecord.AttachmentFolder = newPersonDir;
                    _service?.SaveRecords(_allRecords.ToList());
                }

                SyncAuditServiceToActiveDatabase();
                _auditService?.LogAction("SHAREPOINT_ROOT_RESET", $"Selected new SharePoint attachments root '{normalizedFolder}'.");

                MessageBox.Show(
                    $"SharePoint attachments folder updated to:\n{normalizedFolder}",
                    "Folder Updated",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            // choice == MessageBoxResult.No -> clear saved setting so user is prompted next time
            _service?.RemovePortalConfigSetting("SharePointAttachmentsRoot");

            if (_selectedRecord != null)
            {
                _selectedRecord.AttachmentFolder = string.Empty;
                _service?.SaveRecords(_allRecords.ToList());
            }

            SyncAuditServiceToActiveDatabase();
            _auditService?.LogAction("SHAREPOINT_ROOT_CLEARED", "Cleared saved SharePoint attachments root setting.");

            MessageBox.Show(
                "Saved SharePoint attachments folder cleared. You will be prompted to choose a folder next time you access attachments.",
                "Folder Path Cleared",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void BtnBatchGeneratePdf_Click(object sender, RoutedEventArgs e)
        {
            if (PersonnelDataGrid == null || PersonnelDataGrid.SelectedItems.Count == 0)
            {
                MessageBox.Show("Please select one or more personnel records from the list to generate PDFs.", "Selection Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var selectedRecords = PersonnelDataGrid.SelectedItems.Cast<PersonnelRecord>().ToList();

            // Prompt once for GMS / M&E / Austability / ECOPS categories for the batch
            var options = PromptForChecklistOptions();
            if (options == null) return;

            SyncAuditServiceToActiveDatabase();
            string? activeDbDir = GetActiveDatabaseDirectory();
            var pdfService = new PersonnelApp.Services.PdfAutomationService(activeDbDir);
            var generatedPaths = new List<string>();
            var failedItems = new List<string>();

            foreach (var record in selectedRecords)
            {
                try
                {
                    if (_selectedRecord != null && record == _selectedRecord)
                    {
                        SyncFormToRecord();
                    }

                    string signer = string.IsNullOrWhiteSpace(record.Supervisor) ? "Reviewing Official" : record.Supervisor;

                    string outputPath = pdfService.GenerateCompletedChecklist(
                        record,
                        signer,
                        options.Value.isGms,
                        options.Value.isMe,
                        options.Value.isAustability,
                        options.Value.isEcops
                    );

                    generatedPaths.Add(outputPath);
                }
                catch (Exception ex)
                {
                    failedItems.Add($"{record.FullName}: {ex.Message}");
                }
            }

            string summary = $"Batch PDF generation complete.\nSucceeded: {generatedPaths.Count}\nFailed: {failedItems.Count}";
            if (failedItems.Count > 0)
            {
                summary += "\n\nErrors:\n" + string.Join("\n", failedItems.Take(5));
            }

            MessageBox.Show(summary, "Batch PDF Results", MessageBoxButton.OK,
                failedItems.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);

            if (generatedPaths.Count > 0)
            {
                var openFolderResult = MessageBox.Show(
                    "Would you like to open the folder containing the generated PDFs?",
                    "Open Output Folder",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (openFolderResult == MessageBoxResult.Yes)
                {
                    string? folderPath = Path.GetDirectoryName(generatedPaths[0]);
                    if (!string.IsNullOrWhiteSpace(folderPath) && Directory.Exists(folderPath))
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = folderPath,
                            UseShellExecute = true
                        });
                    }
                }
            }
        }

        private bool _onlyActionRequired = false;

        private bool _onlyStalled = false;

        private void BtnStalledFilter_Click(object sender, RoutedEventArgs e)
        {
            _onlyStalled = !_onlyStalled;

            if (BtnStalledFilter != null)
            {
                BtnStalledFilter.Background = _onlyStalled
                    ? new SolidColorBrush(Color.FromRgb(248, 215, 218))
                    : SystemColors.ControlBrush;
                BtnStalledFilter.FontWeight = _onlyStalled ? FontWeights.Bold : FontWeights.Normal;
            }

            ApplyFilter();
        }

        private bool IsActionRequired(PersonnelRecord record)
        {
            if (record == null || record.IsArchived) return false;

            string rawCompletion = (record.Completion ?? string.Empty).Replace("%", "").Trim();
            bool incompleteChecklist = !double.TryParse(rawCompletion, out double completionPct) || completionPct < 100;

            var (_, daysRemaining, needsRenewal) = CheckContractorExpiration(record);
            bool expirationFlag = daysRemaining < 0 || needsRenewal;
            bool missingCoreDetails = string.IsNullOrWhiteSpace(record.Role) ||
                                    string.IsNullOrWhiteSpace(record.Supervisor) ||
                                    string.IsNullOrWhiteSpace(record.Email);

            return incompleteChecklist || expirationFlag || missingCoreDetails;
        }

        private void BtnActionRequiredFilter_Click(object sender, RoutedEventArgs e)
        {
            _onlyActionRequired = !_onlyActionRequired;

            if (BtnActionRequiredFilter != null)
            {
                BtnActionRequiredFilter.Background = _onlyActionRequired
                    ? new SolidColorBrush(Color.FromRgb(255, 243, 205))
                    : SystemColors.ControlBrush;
                BtnActionRequiredFilter.FontWeight = _onlyActionRequired ? FontWeights.Bold : FontWeights.Normal;
            }

            ApplyFilter();
        }

        private void ResetActionRequiredFilter()
        {
            _onlyActionRequired = false;

            if (BtnActionRequiredFilter != null)
            {
                BtnActionRequiredFilter.Background = SystemColors.ControlBrush;
                BtnActionRequiredFilter.FontWeight = FontWeights.Normal;
            }
        }


        private enum CompletionFilterMode
        {
            All,
            CompletedOnly,
            IncompleteOnly
        }

        private CompletionFilterMode _completionFilterMode = CompletionFilterMode.All;

        private static bool IsRecordCompleted100(PersonnelRecord? record)
        {
            if (record == null || string.IsNullOrWhiteSpace(record.Completion))
                return false;

            string cleaned = record.Completion.Replace("%", "").Trim();
            return double.TryParse(
                cleaned,
                System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture,
                out double pct) && pct >= 100.0;
        }

        private void UpdateCompletionFilterButtons()
        {
            if (BtnCompletedFilter != null)
            {
                bool active = _completionFilterMode == CompletionFilterMode.CompletedOnly;
                BtnCompletedFilter.Background = active
                    ? new SolidColorBrush(Color.FromRgb(212, 237, 218))
                    : SystemColors.ControlBrush;
                BtnCompletedFilter.FontWeight = active ? FontWeights.Bold : FontWeights.Normal;
            }

            if (BtnIncompleteFilter != null)
            {
                bool active = _completionFilterMode == CompletionFilterMode.IncompleteOnly;
                BtnIncompleteFilter.Background = active
                    ? new SolidColorBrush(Color.FromRgb(255, 243, 205))
                    : SystemColors.ControlBrush;
                BtnIncompleteFilter.FontWeight = active ? FontWeights.Bold : FontWeights.Normal;
            }
        }

        private void BtnCompletedFilter_Click(object sender, RoutedEventArgs e)
        {
            _completionFilterMode = _completionFilterMode == CompletionFilterMode.CompletedOnly
                ? CompletionFilterMode.All
                : CompletionFilterMode.CompletedOnly;

            UpdateCompletionFilterButtons();
            ApplyFilter();
        }

        private void BtnIncompleteFilter_Click(object sender, RoutedEventArgs e)
        {
            _completionFilterMode = _completionFilterMode == CompletionFilterMode.IncompleteOnly
                ? CompletionFilterMode.All
                : CompletionFilterMode.IncompleteOnly;

            UpdateCompletionFilterButtons();
            ApplyFilter();
        }


        private void RedactRecordPii(PersonnelRecord record)
        {
            if (record == null) return;

            record.Email = string.Empty;
            record.Phone = string.Empty;
            record.Notes = string.Empty;

            string stamp = DateTime.Now.ToString("dd-MMM-yyyy");
            string auditNote = $"[System] PII redacted on {stamp}.";
            record.StatusNotes = string.IsNullOrWhiteSpace(record.StatusNotes)
                ? auditNote
                : $"{record.StatusNotes} | {auditNote}";
        }

        private void BtnAnonymizeArchivedPii_Click(object sender, RoutedEventArgs e)
        {
            if (ArchiveDataGrid == null || ArchiveDataGrid.SelectedItems.Count == 0)
            {
                MessageBox.Show("Please select one or more archived records to anonymize.", "Selection Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var selectedArchived = ArchiveDataGrid.SelectedItems.Cast<PersonnelRecord>().ToList();

            var confirm = MessageBox.Show(
                $"This will permanently redact Employee/DoD IDs, Email addresses, Phone numbers, and Notes for {selectedArchived.Count} selected archived record(s) while keeping role, date, and completion metrics.\n\nProceed?",
                "Confirm PII Redaction",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            foreach (var record in selectedArchived)
            {
                RedactRecordPii(record);
            }

            _service.SaveRecords(_allRecords.ToList());
            LoadArchiveGrid();

            MessageBox.Show($"Redacted PII for {selectedArchived.Count} archived record(s).", "PII Redacted", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BtnCopyDodId_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(TxtDodId?.Text))
            {
                Clipboard.SetText(TxtDodId.Text.Trim());
            }
        }

        private void BtnCopyEmail_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(TxtEmail?.Text))
            {
                Clipboard.SetText(TxtEmail.Text.Trim());
            }
        }

        private void BtnReorderTask_Click(object sender, RoutedEventArgs e)
        {
            if (!_isAdminMode)
            {
                MessageBox.Show("Switch to Admin Mode to reorder checklist tasks.", "Admin Mode Required", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a personnel record first.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            int selectedIndex = CmbChecklistSelector?.SelectedIndex ?? 0;
            string role = GetEffectiveRole(_selectedRecord);
            string processingType = GetEffectiveProcessingType(_selectedRecord);
            bool includeRenewal = ShouldIncludeRenewalTicket(_selectedRecord);

            var currentTasks = _checklistService.GetEffectiveTasks(
                _selectedRecord,
                selectedIndex,
                role,
                processingType,
                includeRenewal
            );

            if (currentTasks == null || currentTasks.Count == 0)
            {
                MessageBox.Show("There are no tasks in this checklist to reorder.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var workingList = new ObservableCollection<string>(currentTasks);

            var orderWindow = new Window
            {
                Title = "Reorder Checklist Tasks",
                Width = 430,
                Height = 390,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize
            };

            var grid = new Grid { Margin = new Thickness(15) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var lbl = new TextBlock
            {
                Text = "Select a task and use Move Up / Move Down, then click Apply:",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(lbl, 0);
            grid.Children.Add(lbl);

            var listBox = new ListBox
            {
                ItemsSource = workingList,
                SelectedIndex = 0
            };
            Grid.SetRow(listBox, 1);
            grid.Children.Add(listBox);

            var chkApplyAll = new CheckBox
            {
                Content = "Apply this task order to all personnel records",
                Margin = new Thickness(0, 10, 0, 0),
                IsChecked = false
            };
            Grid.SetRow(chkApplyAll, 2);
            grid.Children.Add(chkApplyAll);

            var bottomBar = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };

            var moveButtons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(moveButtons, Dock.Left);
            var btnUp = new Button { Content = "Move Up", Width = 80, Height = 28, Margin = new Thickness(0, 0, 6, 0) };
            var btnDown = new Button { Content = "Move Down", Width = 85, Height = 28 };

            btnUp.Click += (_, _) =>
            {
                int idx = listBox.SelectedIndex;
                if (idx > 0)
                {
                    workingList.Move(idx, idx - 1);
                    listBox.SelectedIndex = idx - 1;
                }
            };

            btnDown.Click += (_, _) =>
            {
                int idx = listBox.SelectedIndex;
                if (idx >= 0 && idx < workingList.Count - 1)
                {
                    workingList.Move(idx, idx + 1);
                    listBox.SelectedIndex = idx + 1;
                }
            };

            moveButtons.Children.Add(btnUp);
            moveButtons.Children.Add(btnDown);
            bottomBar.Children.Add(moveButtons);

            var applyButtons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnApply = new Button { Content = "Apply", Width = 75, Height = 28, Margin = new Thickness(0, 0, 8, 0), IsDefault = true, Background = new SolidColorBrush(Color.FromRgb(212, 237, 218)) };
            var btnCancel = new Button { Content = "Cancel", Width = 75, Height = 28, IsCancel = true };

            bool applied = false;
            btnApply.Click += (_, _) => { applied = true; orderWindow.Close(); };
            btnCancel.Click += (_, _) => { orderWindow.Close(); };

            applyButtons.Children.Add(btnApply);
            applyButtons.Children.Add(btnCancel);
            bottomBar.Children.Add(applyButtons);

            Grid.SetRow(bottomBar, 3);
            grid.Children.Add(bottomBar);

            orderWindow.Content = grid;
            orderWindow.ShowDialog();

            if (applied)
            {
                if (chkApplyAll.IsChecked == true)
                {
                    _checklistService.ApplyTaskOrderToAllRecords(_allRecords, selectedIndex, workingList);
                }
                else
                {
                    _checklistService.ApplyTaskOrder(_selectedRecord, selectedIndex, role, processingType, includeRenewal, workingList);
                }

                _service.SaveRecords(_allRecords.ToList());
                RefreshSelectedRecordReference();
                RebuildChecklistUI();
                UpdateProgress();
            }
        }

        private void BtnResetChecklist_Click(object sender, RoutedEventArgs e)
        {
            if (!_isAdminMode)
            {
                MessageBox.Show("Switch to Admin Mode to reset a checklist to default.", "Admin Mode Required", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a personnel record first.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            int selectedIndex = CmbChecklistSelector?.SelectedIndex ?? 0;
            string checklistName = selectedIndex switch
            {
                0 => "NIPR Checklist",
                1 => "Initial Processing Checklist",
                _ => "GIS Checklist"
            };

            var confirm = MessageBox.Show(
                $"Reset the {checklistName} to default for {_selectedRecord.FullName ?? "this record"}?\n\nThis clears custom task order, additions, edits, and removals for this checklist tab.",
                "Confirm Reset to Default",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            string role = GetEffectiveRole(_selectedRecord);
            string processingType = GetEffectiveProcessingType(_selectedRecord);
            bool includeRenewal = ShouldIncludeRenewalTicket(_selectedRecord);

            _checklistService.ResetChecklistToDefault(_selectedRecord, selectedIndex, role, processingType, includeRenewal);
            _service.SaveRecords(_allRecords.ToList());
            RefreshSelectedRecordReference();
            RebuildChecklistUI();
            UpdateProgress();
        }

        private void BtnChangeAdminPassword_Click(object sender, RoutedEventArgs e)
        {
            if (!_isAdminMode)
            {
                MessageBox.Show("Switch to Admin Mode to change the Admin password.", "Admin Mode Required", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SyncAuditServiceToActiveDatabase();

            var pwdWindow = new Window
            {
                Title = "Change Admin Password",
                Width = 380,
                Height = 250,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize
            };

            var grid = new Grid { Margin = new Thickness(16) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var lblNew = new TextBlock { Text = "New Admin Password:", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
            Grid.SetRow(lblNew, 0);
            grid.Children.Add(lblNew);

            var txtNew = new PasswordBox { Height = 28, Margin = new Thickness(0, 0, 0, 12) };
            Grid.SetRow(txtNew, 1);
            grid.Children.Add(txtNew);

            var lblConfirm = new TextBlock { Text = "Confirm New Password:", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
            Grid.SetRow(lblConfirm, 2);
            grid.Children.Add(lblConfirm);

            var txtConfirm = new PasswordBox { Height = 28, Margin = new Thickness(0, 0, 0, 16) };
            Grid.SetRow(txtConfirm, 3);
            grid.Children.Add(txtConfirm);

            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnSave = new Button
            {
                Content = "Update Password",
                Width = 120,
                Height = 28,
                Margin = new Thickness(0, 0, 8, 0),
                IsDefault = true,
                Background = new SolidColorBrush(Color.FromRgb(212, 237, 218))
            };
            var btnCancel = new Button { Content = "Cancel", Width = 75, Height = 28, IsCancel = true };

            btnSave.Click += (_, _) =>
            {
                string p1 = txtNew.Password;
                string p2 = txtConfirm.Password;

                if (string.IsNullOrWhiteSpace(p1) || p1.Length < 6)
                {
                    MessageBox.Show("Password must be at least 6 characters.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (p1 != p2)
                {
                    MessageBox.Show("Passwords do not match.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                SaveNewAdminPasswordHash(p1);
                _auditService?.LogAction("ADMIN_PASSWORD_CHANGED", $"Admin password updated in {GetAdminConfigFilePath()}");
                MessageBox.Show("Admin password updated successfully.", "Success", MessageBoxButton.OK, MessageBoxImage.Information);
                pwdWindow.Close();
            };

            btnCancel.Click += (_, _) => pwdWindow.Close();

            btnPanel.Children.Add(btnSave);
            btnPanel.Children.Add(btnCancel);
            Grid.SetRow(btnPanel, 4);
            grid.Children.Add(btnPanel);

            pwdWindow.Content = grid;
            pwdWindow.ShowDialog();
        }

        private sealed class BatchNotificationItem
        {
            public PersonnelRecord Record { get; init; } = null!;
            public bool IsSelected { get; set; }
            public string FullName { get; init; } = string.Empty;
            public string Role { get; init; } = string.Empty;
            public string ProcessingType { get; init; } = string.Empty;
            public int DaysRemaining { get; init; }
            public bool NeedsRenewal { get; init; }
            public int MissingTaskCount { get; init; }
            public string StatusSummary { get; init; } = string.Empty;
        }

        private void BtnBatchNotify_Click(object sender, RoutedEventArgs e)
        {
            var selectedRecords = PersonnelDataGrid?.SelectedItems
                .OfType<PersonnelRecord>()
                .ToList() ?? new List<PersonnelRecord>();

            List<PersonnelRecord> targetRecords;
            if (selectedRecords.Count > 1)
            {
                var choice = MessageBox.Show(
                    $"You have {selectedRecords.Count} records selected in the grid.\n\nYes = Notify only the {selectedRecords.Count} selected records\nNo = Scan all active records",
                    "Batch Notify Scope",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (choice == MessageBoxResult.Cancel) return;
                targetRecords = choice == MessageBoxResult.Yes ? selectedRecords : _allRecords.ToList();
            }
            else
            {
                targetRecords = _allRecords.ToList();
            }

            var flaggedLines = new List<string>();
            var emailList = new List<string>();
            DateTime today = DateTime.Today;

            foreach (var record in targetRecords)
            {
                var reasons = new List<string>();

                // 1. Check incomplete progress
                string compStr = (record.Completion ?? "0%").Replace("%", "").Trim();
                if (double.TryParse(compStr, out double pct) && pct < 100.0)
                {
                    reasons.Add($"Checklist at {record.Completion ?? "0%"}");
                }

                // 2. Check upcoming EndDate (within 30 days or overdue)
                if (!string.IsNullOrWhiteSpace(record.EndDate) &&
                    DateTime.TryParse(record.EndDate, out DateTime endDt))
                {
                    int daysLeft = (endDt.Date - today).Days;
                    if (daysLeft < 0)
                        reasons.Add($"Contract/End Date OVERDUE ({record.EndDate})");
                    else if (daysLeft <= 30)
                        reasons.Add($"Ends in {daysLeft} day(s) ({record.EndDate})");
                }

                if (reasons.Count > 0)
                {
                    flaggedLines.Add($"• {record.FullName} ({record.RecordID}) — {string.Join("; ", reasons)}");
                    if (!string.IsNullOrWhiteSpace(record.Email) && !emailList.Contains(record.Email, StringComparer.OrdinalIgnoreCase))
                    {
                        emailList.Add(record.Email);
                    }
                }
            }

            if (flaggedLines.Count == 0)
            {
                MessageBox.Show("No incomplete checklists or upcoming end dates found in the selected scope.", "Batch Notify", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var bodySb = new System.Text.StringBuilder();
            bodySb.AppendLine("Hello,");
            bodySb.AppendLine();
            bodySb.AppendLine("This is an automated status reminder regarding the following personnel processing items:");
            bodySb.AppendLine();
            foreach (var line in flaggedLines)
            {
                bodySb.AppendLine(line);
            }
            bodySb.AppendLine();
            bodySb.AppendLine("Please review and complete any outstanding requirements at your earliest convenience.");

            string preview = $"Found {flaggedLines.Count} record(s) requiring attention:\n\n" +
                             string.Join("\n", flaggedLines.Take(12)) +
                             (flaggedLines.Count > 12 ? $"\n...and {flaggedLines.Count - 12} more." : "") +
                             "\n\nOpen a batch email draft now?";

            if (MessageBox.Show(preview, "Confirm Batch Notification", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                string toRecipients = string.Join(";", emailList);
                string subject = Uri.EscapeDataString($"Action Required: Personnel Processing Reminder ({flaggedLines.Count} Items)");
                string body = Uri.EscapeDataString(bodySb.ToString());
                string mailto = $"mailto:{toRecipients}?subject={subject}&body={body}";

                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = mailto,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Clipboard.SetText(bodySb.ToString());
                MessageBox.Show($"Could not launch email client ({ex.Message}).\n\nThe batch reminder text has been copied to your clipboard instead.", "Copied to Clipboard", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnBulkUpdate_Click(object sender, RoutedEventArgs e)
        {
            var selectedRecords = PersonnelDataGrid?.SelectedItems
                .OfType<PersonnelRecord>()
                .ToList() ?? new List<PersonnelRecord>();

            if (selectedRecords.Count == 0)
            {
                MessageBox.Show("Please select one or more personnel records in the grid first.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var choice = MessageBox.Show(
                $"Update {selectedRecords.Count} selected record(s):\n\n" +
                "Yes = Switch stage to Out-Processing\n" +
                "No = Switch stage to In-Processing\n" +
                "Cancel = Abort without changes",
                "Bulk Stage Update",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (choice == MessageBoxResult.Cancel) return;

            string targetStage = choice == MessageBoxResult.Yes ? "Out-Processing" : "In-Processing";
            string todayStamp = DateTime.Today.ToString("dd-MMM-yyyy");

            foreach (var record in selectedRecords)
            {
                record.ProcessingType = targetStage;
                record.DateSaved = todayStamp;
            }

            SaveAllRecordsSafely();
            RefreshAllViews();

            MessageBox.Show($"{selectedRecords.Count} record(s) set to {targetStage} and saved.", "Bulk Update Complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }


        private void BtnArchiveBatchNotify_Click(object sender, RoutedEventArgs e)
        {
            OpenBatchNotificationsDialog(archivedOnly: true);
        }

        private void OpenBatchNotificationsDialog(bool archivedOnly)
        {
            if (_allRecords == null || _allRecords.Count == 0)
            {
                MessageBox.Show("No personnel records are loaded.", "Batch Notifications", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var scopedRecords = _allRecords
                .Where(r => r != null && (archivedOnly ? r.IsArchived : !r.IsArchived))
                .ToList();

            string scopeLabel = archivedOnly ? "Archived Personnel" : "Active Records";

            if (scopedRecords.Count == 0)
            {
                MessageBox.Show($"No {scopeLabel.ToLowerInvariant()} are loaded.", "Batch Notifications", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var flaggedItems = new List<BatchNotificationItem>();

            foreach (var record in scopedRecords)
            {
                string procType = string.IsNullOrWhiteSpace(record.ProcessingType) ? "In-Processing" : record.ProcessingType.Trim();
                string role = record.Role ?? string.Empty;
                var ctrInfo = CheckContractorExpiration(record);
                bool includeRenewal = ctrInfo.IsSubContractor && ctrInfo.NeedsRenewal;

                var completedList = procType.Equals("Out-Processing", StringComparison.OrdinalIgnoreCase)
                    ? (record.OutProcessingCompletedTasks ?? new List<string>())
                    : (record.InProcessingCompletedTasks ?? new List<string>());
                var completedSet = new HashSet<string>(completedList, StringComparer.OrdinalIgnoreCase);

                int missingCount = 0;
                for (int section = 0; section <= 2; section++)
                {
                    var tasks = _checklistService.GetEffectiveTasks(record, section, role, procType, includeRenewal);
                    missingCount += tasks.Count(t => !completedSet.Contains(t));
                }

                bool isExpiringOrRenewal = ctrInfo.IsSubContractor && (ctrInfo.NeedsRenewal || ctrInfo.DaysRemaining <= 30);
                bool isIncomplete = missingCount > 0;

                if (!isExpiringOrRenewal && !isIncomplete) continue;

                var reasons = new List<string>();
                if (ctrInfo.IsSubContractor)
                {
                    reasons.Add(ctrInfo.DaysRemaining < 0
                        ? $"Expired ({Math.Abs(ctrInfo.DaysRemaining)}d ago)"
                        : $"Expires in {ctrInfo.DaysRemaining}d");
                }
                if (isIncomplete)
                {
                    reasons.Add($"{missingCount} task(s) left");
                }

                flaggedItems.Add(new BatchNotificationItem
                {
                    Record = record,
                    IsSelected = true,
                    FullName = string.IsNullOrWhiteSpace(record.FullName) ? "(Unnamed)" : record.FullName.Trim(),
                    Role = string.IsNullOrWhiteSpace(role) ? "N/A" : role,
                    ProcessingType = procType,
                    DaysRemaining = ctrInfo.DaysRemaining,
                    NeedsRenewal = ctrInfo.NeedsRenewal,
                    MissingTaskCount = missingCount,
                    StatusSummary = string.Join(" | ", reasons)
                });
            }

            if (flaggedItems.Count == 0)
            {
                MessageBox.Show(
                    $"No {scopeLabel.ToLowerInvariant()} currently have expiring contracts (<= 30 days) or incomplete checklists.",
                    "All Caught Up",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var dlg = new Window
            {
                Title = $"Batch Notifications ({scopeLabel}) — Expiring & Incomplete",
                Width = 680,
                Height = 440,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this
            };

            var root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var headerBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var lblInfo = new TextBlock
            {
                Text = $"Found {flaggedItems.Count} record(s) needing attention:",
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            headerBar.Children.Add(lblInfo);

            var quickSelectPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnSelAll = new Button { Content = "Select All", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0) };
            var btnSelNone = new Button { Content = "Clear", Padding = new Thickness(8, 3, 8, 3) };
            var btnRemoveUnchecked = new Button { Content = "Remove Unchecked", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(6, 0, 0, 0) };
            quickSelectPanel.Children.Add(btnSelAll);
            quickSelectPanel.Children.Add(btnSelNone);
            quickSelectPanel.Children.Add(btnRemoveUnchecked);
            DockPanel.SetDock(quickSelectPanel, Dock.Right);
            headerBar.Children.Add(quickSelectPanel);
            Grid.SetRow(headerBar, 0);
            root.Children.Add(headerBar);

            var listBox = new ListBox
            {
                ItemsSource = flaggedItems,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };

            var itemTemplate = new DataTemplate(typeof(BatchNotificationItem));

            var rowFactory = new FrameworkElementFactory(typeof(DockPanel));
            var statusFactory = new FrameworkElementFactory(typeof(TextBlock));
            statusFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(BatchNotificationItem.StatusSummary)));
            statusFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            statusFactory.SetValue(DockPanel.DockProperty, Dock.Right);

            var leftFactory = new FrameworkElementFactory(typeof(StackPanel));
            leftFactory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

            var cbFactory = new FrameworkElementFactory(typeof(CheckBox));
            cbFactory.SetBinding(CheckBox.IsCheckedProperty, new System.Windows.Data.Binding(nameof(BatchNotificationItem.IsSelected)));
            cbFactory.SetValue(CheckBox.VerticalAlignmentProperty, VerticalAlignment.Center);
            cbFactory.SetValue(CheckBox.MarginProperty, new Thickness(0, 0, 8, 0));

            var nameFactory = new FrameworkElementFactory(typeof(TextBlock));
            nameFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(BatchNotificationItem.FullName)));
            nameFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            nameFactory.SetValue(TextBlock.MarginProperty, new Thickness(0, 0, 8, 0));

            var roleFactory = new FrameworkElementFactory(typeof(TextBlock));
            roleFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(BatchNotificationItem.Role))
            {
                StringFormat = "({0})"
            });
            roleFactory.SetValue(TextBlock.ForegroundProperty, Brushes.DimGray);

            leftFactory.AppendChild(cbFactory);
            leftFactory.AppendChild(nameFactory);
            leftFactory.AppendChild(roleFactory);

            rowFactory.AppendChild(statusFactory);
            rowFactory.AppendChild(leftFactory);
            itemTemplate.VisualTree = rowFactory;
            listBox.ItemTemplate = itemTemplate;

            Grid.SetRow(listBox, 1);
            root.Children.Add(listBox);

            btnSelAll.Click += (_, _) =>
            {
                foreach (var item in flaggedItems) item.IsSelected = true;
                listBox.Items.Refresh();
            };
            btnSelNone.Click += (_, _) =>
            {
                foreach (var item in flaggedItems) item.IsSelected = false;
                listBox.Items.Refresh();
            };
            btnRemoveUnchecked.Click += (_, _) =>
            {
                int removed = flaggedItems.RemoveAll(item => !item.IsSelected);
                if (removed > 0)
                {
                    lblInfo.Text = $"Found {flaggedItems.Count} record(s) needing attention:";
                    listBox.Items.Refresh();
                }
            };

            var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var actionPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCopyDigest = new Button { Content = "Copy Digest", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 0) };
            var btnLaunchMails = new Button
            {
                Content = "Launch Mail Drafts",
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 8, 0),
                IsDefault = true
            };
            var btnClose = new Button { Content = "Close", Padding = new Thickness(10, 5, 10, 5), IsCancel = true };

            btnCopyDigest.Click += (_, _) =>
            {
                var chosen = flaggedItems.Where(i => i.IsSelected).ToList();
                if (chosen.Count == 0)
                {
                    MessageBox.Show("Select at least one person first.", "Selection Required", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"Personnel Watchlist Digest — {scopeLabel} ({DateTime.Now:yyyy-MM-dd})");
                sb.AppendLine("----------------------------------------");
                foreach (var item in chosen)
                {
                    sb.AppendLine($"- {item.FullName} [{item.Role} | {item.ProcessingType}]: {item.StatusSummary}");
                }

                Clipboard.SetText(sb.ToString());
                SyncAuditServiceToActiveDatabase();
                _auditService?.LogAction("BATCH_DIGEST_COPIED", $"Copied {scopeLabel.ToLowerInvariant()} batch digest for {chosen.Count} record(s).");
                MessageBox.Show($"Copied digest for {chosen.Count} record(s) to clipboard.", "Copied", MessageBoxButton.OK, MessageBoxImage.Information);
            };

            btnLaunchMails.Click += (_, _) =>
            {
                var chosen = flaggedItems.Where(i => i.IsSelected).ToList();
                if (chosen.Count == 0)
                {
                    MessageBox.Show("Select at least one person first.", "Selection Required", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                if (chosen.Count > 5)
                {
                    var confirm = MessageBox.Show(
                        $"You selected {chosen.Count} people. This will attempt to open {chosen.Count} separate email drafts.\n\nContinue?",
                        "Confirm Multiple Drafts",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                    if (confirm != MessageBoxResult.Yes) return;
                }

                int launched = 0;
                int skippedLong = 0;
                var overflowBodies = new List<string>();

                foreach (var item in chosen)
                {
                    string toAddr = (!string.IsNullOrWhiteSpace(item.Record.Supervisor) && item.Record.Supervisor.Contains("@"))
                        ? item.Record.Supervisor.Trim()
                        : string.Empty;
                    string ccAddr = item.Record.Email?.Trim() ?? string.Empty;
                    string recRole = string.IsNullOrWhiteSpace(item.Record.Role) ? "N/A" : item.Record.Role.Trim();

                    string missingSection = BuildMissingTasksEmailSection(
                        item.Record,
                        item.Record.Role ?? string.Empty,
                        item.ProcessingType,
                        item.NeedsRenewal);

                    var bodyBuilder = new System.Text.StringBuilder();
                    bodyBuilder.AppendLine("Hello,");
                    bodyBuilder.AppendLine();
                    bodyBuilder.AppendLine($"Following up on {item.FullName} ({recRole}, {item.ProcessingType}).");
                    bodyBuilder.AppendLine($"Status: {item.StatusSummary}");
                    bodyBuilder.AppendLine();
                    bodyBuilder.Append(missingSection);
                    bodyBuilder.AppendLine("Regards,");
                    bodyBuilder.AppendLine("Personnel Processing System");

                    string rawBody = bodyBuilder.ToString();
                    string subj = Uri.EscapeDataString($"Personnel Action / Status: {item.FullName} ({item.StatusSummary})");
                    string url = $"mailto:{Uri.EscapeDataString(toAddr)}?cc={Uri.EscapeDataString(ccAddr)}&subject={subj}&body={Uri.EscapeDataString(rawBody)}";

                    if (url.Length <= 2000)
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                            launched++;
                        }
                        catch
                        {
                            // Continue launching remaining drafts
                        }
                    }
                    else
                    {
                        skippedLong++;
                        overflowBodies.Add($"=== {item.FullName} ===\r\n{rawBody}");
                    }
                }

                if (overflowBodies.Count > 0)
                {
                    Clipboard.SetText(string.Join("\r\n\r\n", overflowBodies));
                }

                SyncAuditServiceToActiveDatabase();
                _auditService?.LogAction("BATCH_EMAIL_DRAFTS", $"Launched {launched} of {chosen.Count} {scopeLabel.ToLowerInvariant()} batch email draft(s) ({skippedLong} copied due to length).");

                string resultMsg = $"Launched {launched} email draft(s).";
                if (skippedLong > 0)
                {
                    resultMsg += $"\n{skippedLong} draft(s) exceeded mailto length limits and were copied to your clipboard.";
                }

                MessageBox.Show(resultMsg, "Batch Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            };

            btnClose.Click += (_, _) => dlg.Close();

            actionPanel.Children.Add(btnCopyDigest);
            actionPanel.Children.Add(btnLaunchMails);
            actionPanel.Children.Add(btnClose);
            DockPanel.SetDock(actionPanel, Dock.Right);
            footer.Children.Add(actionPanel);
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            dlg.Content = root;
            dlg.ShowDialog();
        }

        private sealed class BatchNotifyCandidate
        {
            public PersonnelRecord Record { get; init; } = null!;
            public bool IsSelected { get; set; } = true;
            public string DisplayText { get; init; } = string.Empty;
        }

        private List<PersonnelRecord>? PromptBatchNotifySelection(IEnumerable<PersonnelRecord> candidates)
        {
            var items = candidates
                .Select(r => new BatchNotifyCandidate
                {
                    Record = r,
                    IsSelected = true,
                    DisplayText = $"{r.RecordID} - {r.LastName}, {r.FirstName} ({r.Email})"
                })
                .ToList();

            if (items.Count == 0)
            {
                return new List<PersonnelRecord>();
            }

            var window = new Window
            {
                Title = "Confirm Batch Notification Recipients",
                Width = 520,
                Height = 380,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.CanResizeWithGrip
            };

            var root = new Grid { Margin = new Thickness(12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new TextBlock
            {
                Text = "Uncheck anyone you want to exclude from this batch notification:",
                Margin = new Thickness(0, 0, 0, 8),
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            var listBox = new ListBox
            {
                ItemsSource = items,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };

            var itemTemplate = new DataTemplate(typeof(BatchNotifyCandidate));
            var checkFactory = new FrameworkElementFactory(typeof(CheckBox));
            checkFactory.SetBinding(CheckBox.IsCheckedProperty, new System.Windows.Data.Binding(nameof(BatchNotifyCandidate.IsSelected))
            {
                Mode = System.Windows.Data.BindingMode.TwoWay
            });
            checkFactory.SetBinding(ContentControl.ContentProperty, new System.Windows.Data.Binding(nameof(BatchNotifyCandidate.DisplayText)));
            checkFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(2));
            itemTemplate.VisualTree = checkFactory;
            listBox.ItemTemplate = itemTemplate;

            Grid.SetRow(listBox, 1);
            root.Children.Add(listBox);

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 0)
            };

            var sendBtn = new Button
            {
                Content = "Continue",
                Width = 90,
                Height = 28,
                IsDefault = true,
                Margin = new Thickness(0, 0, 8, 0)
            };
            sendBtn.Click += (_, _) =>
            {
                window.DialogResult = true;
                window.Close();
            };

            var cancelBtn = new Button
            {
                Content = "Cancel",
                Width = 80,
                Height = 28,
                IsCancel = true
            };

            buttonPanel.Children.Add(sendBtn);
            buttonPanel.Children.Add(cancelBtn);
            Grid.SetRow(buttonPanel, 2);
            root.Children.Add(buttonPanel);

            window.Content = root;

            bool? result = window.ShowDialog();
            if (result != true)
            {
                return null;
            }

            return items
                .Where(x => x.IsSelected)
                .Select(x => x.Record)
                .ToList();
        }

        private string GetConfiguredSharePointRoot()
        {
            try
            {
                var config = _service?.LoadPortalConfig();
                if (config != null &&
                    config.TryGetValue("SharePointAttachmentsRoot", out string? configuredPath) &&
                    !string.IsNullOrWhiteSpace(configuredPath))
                {
                    string trimmed = configuredPath.Trim();
                    if (!trimmed.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
                        Directory.Exists(trimmed))
                    {
                        return trimmed;
                    }
                }
            }
            catch
            {
                // Ignore config read errors and fall back
            }

            return string.Empty;
        }

        private void OpenAttachmentsFolder()
        {
            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select a personnel record to view their attachments folder.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                SyncAuditServiceToActiveDatabase();
                string personDir = GetPersonnelAttachmentDirectory(_selectedRecord, createIfMissing: true);
                _selectedRecord.AttachmentFolder = personDir;

                Directory.CreateDirectory(personDir);
                Process.Start(new ProcessStartInfo
                {
                    FileName = personDir,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open attachments folder: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private string? PromptForSharePointRoot(string? initialPath = null)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Select Your Synced SharePoint Attachments Folder",
                InitialDirectory = !string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath)
                    ? initialPath
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };

            return dlg.ShowDialog(this) == true ? dlg.FolderName : null;
        }

        private void ChangeSharePointAttachmentsFolder()
        {
            string currentRoot = GetConfiguredSharePointRoot();
            string? chosenFolder = PromptForSharePointRoot(currentRoot);

            if (string.IsNullOrWhiteSpace(chosenFolder))
            {
                return;
            }

            string normalizedFolder = chosenFolder.Trim();
            _service?.SavePortalConfigSetting("SharePointAttachmentsRoot", normalizedFolder);

            if (_selectedRecord != null)
            {
                string newPersonDir = Path.Combine(
                    normalizedFolder,
                    BuildPersonFolderName(_selectedRecord, includeFirstName: false));

                Directory.CreateDirectory(newPersonDir);
                _selectedRecord.AttachmentFolder = newPersonDir;
                _service?.SaveRecords(_allRecords.ToList());
            }

            SyncAuditServiceToActiveDatabase();
            _auditService?.LogAction("SHAREPOINT_ROOT_UPDATED", $"Updated SharePoint attachments root to '{normalizedFolder}'.");

            MessageBox.Show(
                $"SharePoint attachments folder updated to:\n{normalizedFolder}",
                "Attachments Folder Updated",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void BtnViewAuditLog_Click(object sender, RoutedEventArgs e)
        {
            if (!_isAdminMode) return;

            SyncAuditServiceToActiveDatabase();
            string logPath = _auditService.GetLogFilePath();
            var allEntries = _reportingService.LoadAuditEntries(logPath);

            if (allEntries.Count == 0)
            {
                MessageBox.Show("No admin actions have been logged yet.", "Admin Audit Log", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var logWindow = new Window
            {
                Title = "Admin Audit Log Viewer",
                Width = 860,
                Height = 520,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this
            };

            var root = new Grid { Margin = new Thickness(12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Top Filter Bar
            var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };

            var actionTypes = new List<string> { "All Actions" };
            actionTypes.AddRange(allEntries
                .Select(x => x.Action)
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(a => a));

            var cmbActionFilter = new ComboBox
            {
                ItemsSource = actionTypes,
                SelectedIndex = 0,
                Width = 190,
                Height = 26,
                Margin = new Thickness(0, 0, 8, 0)
            };
            DockPanel.SetDock(cmbActionFilter, Dock.Left);
            topBar.Children.Add(cmbActionFilter);

            var txtSearch = new TextBox
            {
                Height = 26,
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "Filter by user, action, timestamp, or details..."
            };
            topBar.Children.Add(txtSearch);

            Grid.SetRow(topBar, 0);
            root.Children.Add(topBar);

            // Center DataGrid
            var grid = new DataGrid
            {
                AutoGenerateColumns = false,
                IsReadOnly = true,
                ItemsSource = allEntries,
                AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(248, 249, 250)),
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
            };

            grid.Columns.Add(new DataGridTextColumn { Header = "Timestamp", Binding = new System.Windows.Data.Binding(nameof(AuditLogEntry.Timestamp)), Width = 145 });
            grid.Columns.Add(new DataGridTextColumn { Header = "User", Binding = new System.Windows.Data.Binding(nameof(AuditLogEntry.User)), Width = 120 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Action", Binding = new System.Windows.Data.Binding(nameof(AuditLogEntry.Action)), Width = 175 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Details", Binding = new System.Windows.Data.Binding(nameof(AuditLogEntry.Details)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

            Grid.SetRow(grid, 1);
            root.Children.Add(grid);

            var lblCount = new TextBlock
            {
                Text = $"Showing {allEntries.Count} of {allEntries.Count} entries",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brushes.DimGray
            };

            void ApplyLogFilter()
            {
                string selectedAction = cmbActionFilter.SelectedItem?.ToString() ?? "All Actions";
                string term = txtSearch.Text?.Trim() ?? string.Empty;

                var filtered = allEntries.Where(entry =>
                    (selectedAction == "All Actions" || string.Equals(entry.Action, selectedAction, StringComparison.OrdinalIgnoreCase)) &&
                    (string.IsNullOrEmpty(term) ||
                     entry.RawLine.Contains(term, StringComparison.OrdinalIgnoreCase))
                ).ToList();

                grid.ItemsSource = filtered;
                lblCount.Text = $"Showing {filtered.Count} of {allEntries.Count} entries";
            }

            cmbActionFilter.SelectionChanged += (_, _) => ApplyLogFilter();
            txtSearch.TextChanged += (_, _) => ApplyLogFilter();

            // Bottom Action Bar
            var bottomBar = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(lblCount, Dock.Left);
            bottomBar.Children.Add(lblCount);

            var btnStack = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCopy = new Button { Content = "Copy Filtered", Width = 105, Height = 28, Margin = new Thickness(0, 0, 8, 0) };
            var btnOpenRaw = new Button { Content = "Open Raw File", Width = 105, Height = 28, Margin = new Thickness(0, 0, 8, 0) };
            var btnClose = new Button { Content = "Close", Width = 80, Height = 28, IsCancel = true };

            btnCopy.Click += (_, _) =>
            {
                if (grid.ItemsSource is IEnumerable<AuditLogEntry> visible)
                {
                    var lines = visible.Select(v => v.RawLine).ToList();
                    Clipboard.SetText(string.Join(Environment.NewLine, lines));
                    MessageBox.Show($"Copied {lines.Count} log line(s) to clipboard.", "Copied", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            };

            btnOpenRaw.Click += (_, _) =>
            {
                Process.Start(new ProcessStartInfo { FileName = logPath, UseShellExecute = true });
            };

            btnClose.Click += (_, _) => logWindow.Close();

            btnStack.Children.Add(btnCopy);
            btnStack.Children.Add(btnOpenRaw);
            btnStack.Children.Add(btnClose);
            DockPanel.SetDock(btnStack, Dock.Right);
            bottomBar.Children.Add(btnStack);

            Grid.SetRow(bottomBar, 2);
            root.Children.Add(bottomBar);

            logWindow.Content = root;
            logWindow.ShowDialog();
        }

        private void BtnExportWatchlist_Click(object sender, RoutedEventArgs e)
        {
            if (_allRecords == null || _allRecords.Count == 0)
            {
                MessageBox.Show("No personnel records are loaded.", "Watchlist Export", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var watchlist = _reportingService.BuildStalledAndExpiringWatchlist(
                _allRecords,
                CheckContractorExpiration,
                stalledThresholdDays: 14);

            if (watchlist.Count == 0)
            {
                MessageBox.Show("No active records are currently stalled (>14 days) or expiring/needing renewal.", "Watchlist Clean", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var choice = MessageBox.Show(
                $"Found {watchlist.Count} stalled (>14d) or expiring/renewal record(s).\n\n" +
                "Click YES to export to a CSV file,\n" +
                "Click NO to copy a formatted text digest to your clipboard,\n" +
                "or click CANCEL to abort.",
                "Export Stalled & Expiring Watchlist",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (choice == MessageBoxResult.Cancel) return;

            if (choice == MessageBoxResult.No)
            {
                string digest = _reportingService.FormatWatchlistDigest(watchlist);
                Clipboard.SetText(digest);

                SyncAuditServiceToActiveDatabase();
                _auditService?.LogAction("WATCHLIST_DIGEST_COPIED", $"Copied stalled/expiring watchlist digest ({watchlist.Count} record(s)).");

                MessageBox.Show($"Copied digest for {watchlist.Count} record(s) to clipboard.", "Digest Copied", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var saveDlg = new SaveFileDialog
            {
                Title = "Export Stalled & Expiring Watchlist CSV",
                Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*",
                FileName = $"PersonnelWatchlist_{DateTime.Now:yyyyMMdd}.csv"
            };

            if (saveDlg.ShowDialog() == true)
            {
                _reportingService.ExportWatchlistCsv(saveDlg.FileName, watchlist);

                SyncAuditServiceToActiveDatabase();
                _auditService?.LogAction("WATCHLIST_CSV_EXPORTED", $"Exported {watchlist.Count} watchlist record(s) to '{saveDlg.FileName}'.");

                MessageBox.Show($"Exported {watchlist.Count} record(s) to:\n{saveDlg.FileName}", "Export Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }


        private void MenuExit_Click(object sender, RoutedEventArgs e)
        {
            Application.Current.Shutdown();
        }

        private void MenuClearStaleLock_Click(object sender, RoutedEventArgs e)
        {
            string? csvPath = _service?.CurrentCsvPath;
            if (string.IsNullOrWhiteSpace(csvPath))
            {
                MessageBox.Show("No active database file is loaded.", "Clear Stale Lock", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string lockPath = _concurrencyService.GetLockFilePath(csvPath);
            if (!File.Exists(lockPath))
            {
                MessageBox.Show("No lock file exists for the active database.", "Clear Stale Lock", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_concurrencyService.TryClearStaleLock(lockPath, out string? error))
            {
                _concurrencyService.AcquireLock(csvPath, this);
                MessageBox.Show("Stale lock cleared and active lock acquired.", "Lock Cleared", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show($"Could not clear lock file:\n{error}", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private string BuildBatchMailtoUri(IEnumerable<PersonnelRecord> selectedRecords, ChecklistService checklistService)
        {
            var records = selectedRecords
                .Where(r => !string.IsNullOrWhiteSpace(r.Email))
                .ToList();

            if (records.Count == 0)
                return string.Empty;

            string recipients = string.Join(";", records.Select(r => r.Email.Trim()).Distinct(StringComparer.OrdinalIgnoreCase));
            string subject = records.Count == 1
                ? $"Checklist Action Items - {records[0].FirstName} {records[0].LastName}".Trim()
                : $"Checklist Action Items ({records.Count} Personnel)";

            var bodyBuilder = new System.Text.StringBuilder();
            bodyBuilder.AppendLine("Pending checklist items:");
            bodyBuilder.AppendLine();

            foreach (var record in records)
            {
                string stage = string.IsNullOrWhiteSpace(record.ProcessingType) ? "In-Processing" : record.ProcessingType;
                var completedSet = new HashSet<string>(
                    string.Equals(stage, "Out-Processing", StringComparison.OrdinalIgnoreCase)
                        ? (record.OutProcessingCompletedTasks ?? new List<string>())
                        : (record.InProcessingCompletedTasks ?? new List<string>()),
                    StringComparer.OrdinalIgnoreCase);

                var effectiveTasks = new List<string>();
                for (int section = 0; section < 3; section++)
                {
                    effectiveTasks.AddRange(checklistService.GetEffectiveTasks(record, section, record.Role ?? string.Empty, stage));
                }

                var pendingTasks = effectiveTasks
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(t => !completedSet.Contains(t))
                    .ToList();

                string displayName = $"{record.FirstName} {record.LastName}".Trim();
                if (string.IsNullOrEmpty(displayName))
                    displayName = record.Email;

                bodyBuilder.AppendLine($"- {displayName} ({stage}, {record.Completion ?? "0%"}):");
                if (pendingTasks.Count == 0)
                {
                    bodyBuilder.AppendLine("  All effective tasks completed.");
                }
                else
                {
                    foreach (var task in pendingTasks.Take(10))
                    {
                        bodyBuilder.AppendLine($"  * {task}");
                    }
                    if (pendingTasks.Count > 10)
                    {
                        bodyBuilder.AppendLine($"  * ...and {pendingTasks.Count - 10} more item(s)");
                    }
                }
                bodyBuilder.AppendLine();
            }

            string escapedSubject = Uri.EscapeDataString(subject);
            string escapedBody = Uri.EscapeDataString(bodyBuilder.ToString());
            string uri = $"mailto:{Uri.EscapeDataString(recipients)}?subject={escapedSubject}&body={escapedBody}";

            // Guard against overly long mailto URIs in Windows shell launches
            return uri.Length <= 1900
                ? uri
                : $"mailto:{Uri.EscapeDataString(recipients)}?subject={escapedSubject}";
        }


        private bool TryOpenAttachmentFolder(PersonnelRecord record, bool createIfMissing = true)
        {
            if (record == null)
                return false;

            string folderPath = record.AttachmentFolder?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(folderPath))
                return false;

            string fullPath = Path.GetFullPath(folderPath);
            if (!Directory.Exists(fullPath))
            {
                if (!createIfMissing)
                    return false;

                Directory.CreateDirectory(fullPath);
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = fullPath,
                UseShellExecute = true
            });
            return true;
        }

        private bool ApplyBulkStageOrArchiveUpdate(
            IEnumerable<PersonnelRecord> selectedRecords,
            string targetStage,
            bool? targetArchived,
            PersonnelService personnelService)
        {
            var targets = (selectedRecords ?? Enumerable.Empty<PersonnelRecord>())
                .Where(r => r != null)
                .ToList();

            if (targets.Count == 0)
                return false;

            bool willArchive = targetArchived == true;
            if (targets.Count > 1 || willArchive)
            {
                string actionSummary = willArchive
                    ? $"archive {targets.Count} record(s) and set stage to '{targetStage}'"
                    : $"update {targets.Count} record(s) to '{targetStage}'";

                var confirmResult = System.Windows.MessageBox.Show(
                    $"Are you sure you want to {actionSummary}?",
                    "Confirm Bulk Update",
                    System.Windows.MessageBoxButton.YesNo,
                    System.Windows.MessageBoxImage.Question);

                if (confirmResult != System.Windows.MessageBoxResult.Yes)
                    return false;
            }

            string todayStr = DateTime.Today.ToString("dd-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture);

            foreach (var record in targets)
            {
                if (!string.IsNullOrWhiteSpace(targetStage))
                {
                    record.ProcessingType = targetStage;
                }

                if (targetArchived.HasValue)
                {
                    record.IsArchived = targetArchived.Value;

                    if (targetArchived.Value && string.IsNullOrWhiteSpace(record.EndDate))
                    {
                        record.EndDate = todayStr;
                    }
                }

                record.DateSaved = todayStr;
            }

            // Keep InProcessingCompletedTasks and OutProcessingCompletedTasks intact
            // so prior onboarding history is preserved when moving to Out-Processing.
            var allRecords = personnelService.LoadRecords();
            var updatesById = targets.ToDictionary(r => r.RecordID);

            foreach (var existing in allRecords)
            {
                if (updatesById.TryGetValue(existing.RecordID, out var updated))
                {
                    existing.ProcessingType = updated.ProcessingType;
                    existing.IsArchived = updated.IsArchived;
                    existing.EndDate = updated.EndDate;
                    existing.DateSaved = updated.DateSaved;
                }
            }

            personnelService.SaveRecords(allRecords);
            return true;
        }

        private void BtnBulkStageUpdate_Click(object sender, RoutedEventArgs e)
        {
            var selectedRecords = PersonnelDataGrid?.SelectedItems
                .OfType<PersonnelRecord>()
                .ToList() ?? new List<PersonnelRecord>();

            if (selectedRecords.Count == 0)
            {
                MessageBox.Show(
                    "Select one or more personnel records first.",
                    "No Selection",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            string targetStage = "Out-Processing";
            bool? targetArchived = null;

            bool updated = ApplyBulkStageOrArchiveUpdate(
                selectedRecords,
                targetStage: targetStage,
                targetArchived: targetArchived,
                _service);

            if (updated)
            {
                RefreshAllViews();
            }
        }


        private List<PersonnelRecord> GetRecordNavigationSequence()
        {
            if (PersonnelDataGrid?.ItemsSource is IEnumerable<PersonnelRecord> gridItems)
            {
                var visible = gridItems.Where(r => r != null).ToList();
                if (visible.Count > 0)
                    return visible;
            }

            return _allRecords?
                .Where(r => r != null && !r.IsArchived)
                .ToList() ?? new List<PersonnelRecord>();
        }

        private void NavigateRecord(int offset)
        {
            var sequence = GetRecordNavigationSequence();
            if (sequence.Count == 0)
            {
                MessageBox.Show("No personnel records available to navigate.", "Navigation", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_selectedRecord != null)
            {
                SyncFormToRecord();
            }

            int currentIndex = _selectedRecord != null
                ? sequence.FindIndex(r => r.RecordID == _selectedRecord.RecordID)
                : -1;

            int targetIndex;
            if (currentIndex < 0)
            {
                targetIndex = offset < 0 ? sequence.Count - 1 : 0;
            }
            else
            {
                // Wrap around cleanly in either direction
                targetIndex = (currentIndex + offset + sequence.Count) % sequence.Count;
            }

            var targetRecord = sequence[targetIndex];

            if (PersonnelDataGrid != null && sequence.Contains(targetRecord))
            {
                PersonnelDataGrid.SelectedItem = targetRecord;
                PersonnelDataGrid.ScrollIntoView(targetRecord);
            }

            LoadRecordIntoForm(targetRecord);
            UpdateContractorTrackerUI();

            if (TxtStatus != null)
            {
                TxtStatus.Text = $"Viewing record {targetIndex + 1} of {sequence.Count}: {targetRecord.FullName}";
            }
        }

        private void BtnPreviousRecord_Click(object sender, RoutedEventArgs e)
        {
            NavigateRecord(-1);
        }

        private void BtnNextRecord_Click(object sender, RoutedEventArgs e)
        {
            NavigateRecord(1);
        }


    }
}
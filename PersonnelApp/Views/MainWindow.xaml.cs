using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PersonnelApp.Models;
using PersonnelApp.Services;
using System.Diagnostics;
using System.Threading.Tasks;
using System.IO;

namespace PersonnelApp.Views
{
    public partial class MainWindow : Window
    {
        //private PersonnelService _service;
        private ObservableCollection<PersonnelRecord> _allRecords;
        private PersonnelRecord? _selectedRecord;
        private bool _isInitializedUI = false;
        private bool _isUpdatingUI = false;

        private PersonnelService _service = new PersonnelService();
        private readonly ChecklistService _checklistService = new ChecklistService();

        private readonly RecordWorkflowService _workflowService = new();

        private readonly DatabaseConcurrencyService _concurrencyService = new();

        private readonly ReportingAndAuditService _reportingService = new();

        private readonly LocalBackupService _backupService = new();

        private bool SaveAllRecordsSafely()
        {
            string? csvPath = _service?.CurrentCsvPath;

            if (!_concurrencyService.ConfirmSafeToSave(csvPath, this))
                return false;

            try
            {
                RefreshSelectedRecordReference();
                _service.SaveRecords(_allRecords.ToList());
                _concurrencyService.RecordSnapshot(csvPath);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Could not save changes to the database:\n{ex.Message}\n\n" +
                    "Check that the CSV file is not open in Excel or locked by OneDrive.",
                    "Save Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return false;
            }
        }

        private AdminAuditService _auditService = new AdminAuditService(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PersonnelApp")
        );

        public MainWindow()
        {
            InitializeComponent();
            PersonnelDataGrid.LoadingRow += PersonnelDataGrid_LoadingRow;
            _service = new PersonnelService();
            _allRecords = new ObservableCollection<PersonnelRecord>();
            
            LoadData();
            _isInitializedUI = true;
            RebuildChecklistUI();
            UpdateAdminModeUI();

            ShowComplianceReminders();
        }

        private void LoadData()
        {
            var loaded = _service.LoadRecords();
            _allRecords = new ObservableCollection<PersonnelRecord>(loaded);
            ApplyFilter();
            if (TxtStatus != null)
                TxtStatus.Text = $"Loaded {_allRecords.Count} records successfully.";

            _concurrencyService.RecordSnapshot(_service?.CurrentCsvPath);
            _concurrencyService.AcquireLock(_service?.CurrentCsvPath, this);
        }

        private void CmbStatusFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitializedUI) return;
            ApplyFilter();
        }

        private void TxtSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isInitializedUI) return;
            ApplyFilter();
        }
        private void CmbSearchField_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitializedUI) return;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            if (PersonnelDataGrid == null || CmbSearchField == null || _allRecords == null) return;

            var activeRecords = _allRecords.Where(r => !r.IsArchived).ToList();

            if (TxtRecordsKpiSummary != null)
            {
                int inProc = activeRecords.Count(r => string.Equals(r.ProcessingType, "In-Processing", StringComparison.OrdinalIgnoreCase));
                int outProc = activeRecords.Count(r => string.Equals(r.ProcessingType, "Out-Processing", StringComparison.OrdinalIgnoreCase));
                int actionReq = activeRecords.Count(IsActionRequired);
                int stalledCount = activeRecords.Count(r => _reportingService.IsRecordStalled(r, 14));
                int expiringCtr = activeRecords.Count(r =>
                {
                    var (isCtr, days, renewal) = CheckContractorExpiration(r);
                    return isCtr && (days < 0 || renewal);
                });

                TxtRecordsKpiSummary.Text = $"Active: {activeRecords.Count} | In: {inProc} | Out: {outProc} | Action Req: {actionReq} | Stalled (>14d): {stalledCount} | Expiring CTR: {expiringCtr}";
            }

            var query = activeRecords.AsEnumerable();

            string searchField = (CmbSearchField.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Last Name";
            string searchText = TxtSearchBox?.Text?.Trim().ToLower() ?? string.Empty;

            if (!string.IsNullOrEmpty(searchText))
            {
                string normalizedSearch = searchText.ToLower();
                switch (searchField)
                {
                    case "RecordID #":
                        query = query.Where(r => r.RecordID.ToString().Contains(searchText));
                        break;
                    case "Last Name":
                        query = query.Where(r => r.LastName != null && r.LastName.ToLower().Contains(searchText));
                        break;
                    case "First Name":
                        query = query.Where(r => r.FirstName != null && r.FirstName.ToLower().Contains(searchText));
                        break;
                    case "Personnel Type":
                        query = query.Where(r => r.PersonnelType != null && r.PersonnelType.ToLower().Contains(searchText));
                        break;
                    case "Processing Type":
                        query = query.Where(r => r.ProcessingType != null && r.ProcessingType.ToLower().Contains(normalizedSearch));
                        break;
                    case "Start Date":
                        query = query.Where(r => r.StartDate != null && r.StartDate.ToLower().Contains(searchText));
                        break;
                    case "Role":
                        query = query.Where(r => r.Role != null && r.Role.ToLower().Contains(searchText));
                        break;
                    case "Supervisor":
                        query = query.Where(r => r.Supervisor != null && r.Supervisor.ToLower().Contains(searchText));
                        break;
                    default:
                        query = query.Where(r =>
                            (r.LastName != null && r.LastName.ToLower().Contains(searchText)) ||
                            (r.FirstName != null && r.FirstName.ToLower().Contains(searchText)) ||
                            (r.PersonnelType != null && r.PersonnelType.ToLower().Contains(searchText)) ||
                            (r.ProcessingType != null && r.ProcessingType.ToLower().Contains(normalizedSearch)) ||
                            (r.Role != null && r.Role.ToLower().Contains(searchText)) ||
                            (r.Supervisor != null && r.Supervisor.ToLower().Contains(searchText)) ||
                            r.RecordID.ToString().Contains(searchText)
                        );
                        break;
                }
            }

            if (_onlyActionRequired)
            {
                query = query.Where(IsActionRequired);
            }

            if (_onlyStalled)
            {
                query = query.Where(r => _reportingService.IsRecordStalled(r, 14));
            }

            if (_completionFilterMode == CompletionFilterMode.CompletedOnly)
            {
                query = query.Where(IsRecordCompleted100);
            }
            else if (_completionFilterMode == CompletionFilterMode.IncompleteOnly)
            {
                query = query.Where(r => !IsRecordCompleted100(r));
            }

            PersonnelDataGrid.ItemsSource = query.ToList();

            var stalledCol = PersonnelDataGrid.Columns
                .OfType<DataGridTextColumn>()
                .FirstOrDefault(c => c.Header?.ToString() == "Aging / Stalled");

            if (stalledCol == null)
            {
                stalledCol = new DataGridTextColumn
                {
                    Header = "Aging / Stalled",
                    IsReadOnly = true,
                    Width = new DataGridLength(115)
                };
                PersonnelDataGrid.Columns.Add(stalledCol);
            }
        }

        private void TxtSearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                ApplyFilter();
            }
        }
  

        private void GridPersonnel_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitializedUI) return;
            if (PersonnelDataGrid.SelectedItem is PersonnelRecord record) //[cite: 6]
            {
                LoadRecordIntoForm(record);
            }
        }

        private void GridCell_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (!_isInitializedUI) return;

            PersonnelRecord? targetRecord = null;
            var dep = e.OriginalSource as DependencyObject;
            while (dep != null && dep is not DataGridRow)
            {
                dep = VisualTreeHelper.GetParent(dep);
            }

            if (dep is DataGridRow row && row.Item is PersonnelRecord rowRecord)
            {
                targetRecord = rowRecord;
                PersonnelDataGrid.SelectedItem = rowRecord;
            }
            else if (PersonnelDataGrid.SelectedItem is PersonnelRecord selectedRecord)
            {
                targetRecord = selectedRecord;
            }

            if (targetRecord != null)
            {
                LoadRecordIntoForm(targetRecord);
                UpdateContractorTrackerUI();
                if (MainTabs != null) MainTabs.SelectedIndex = 0;
            }
        }

        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (!_isInitializedUI) return;
            if (Keyboard.Modifiers != ModifierKeys.Control) return;

            if (e.Key == Key.S)
            {
                e.Handled = true;

                // Don't create a blank record from an empty form
                if (_selectedRecord == null &&
                    string.IsNullOrWhiteSpace(TxtFirstName?.Text) &&
                    string.IsNullOrWhiteSpace(TxtLastName?.Text))
                    return;

                // Same path as the Save button: reads the form, checks duplicates, saves
                BtnSaveRecord_Click(this, new RoutedEventArgs());
            }
            else if (e.Key == Key.N)
            {
                e.Handled = true;
                BtnClear_Click(this, new RoutedEventArgs());
            }
            else if (e.Key == Key.F)
            {
                e.Handled = true;
                var searchBox = FindActiveTabSearchBox();
                if (searchBox != null)
                {
                    searchBox.Focus();
                    searchBox.SelectAll();
                }
            }
        }

        private System.Windows.Controls.TextBox? FindActiveTabSearchBox()
        {
            System.Windows.DependencyObject? root = MainTabs?.SelectedContent as System.Windows.DependencyObject ?? this;
            return FindFirstSearchTextBox(root);
        }

        private static System.Windows.Controls.TextBox? FindFirstSearchTextBox(System.Windows.DependencyObject? parent)
        {
            if (parent == null) return null;

            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is System.Windows.Controls.TextBox tb &&
                    !string.IsNullOrWhiteSpace(tb.Name) &&
                    tb.Name.IndexOf("Search", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return tb;
                }

                var nested = FindFirstSearchTextBox(child);
                if (nested != null) return nested;
            }

            return null;
        }

        private void PersonnelDataGrid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (!_isInitializedUI) return;

            if (e.Key == System.Windows.Input.Key.Enter && PersonnelDataGrid.SelectedItem is PersonnelRecord selectedRecord)
            {
                e.Handled = true;
                LoadRecordIntoForm(selectedRecord);
                UpdateContractorTrackerUI();
                if (MainTabs != null) MainTabs.SelectedIndex = 0;
            }
        }

        private void CmbChecklistSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitializedUI || _isUpdatingUI) return;
            RebuildChecklistUI();
        }

        private void RefreshSelectedRecordReference()
        {
            if (_selectedRecord == null || _allRecords == null) return;

            var match = _allRecords.FirstOrDefault(r => r.RecordID == _selectedRecord.RecordID);
            if (match != null)
            {
                _selectedRecord = match;
            }
        }

        private void RebuildChecklistUI()
        {
            if (!_isInitializedUI || TasksStackPanel == null || CmbChecklistSelector == null) return;

            RefreshSelectedRecordReference();
            UpdateContractorTrackerUI();

            _isUpdatingUI = true;
            try
            {
                TasksStackPanel.Children.Clear();

                int selectedIndex = CmbChecklistSelector.SelectedIndex;
                if (selectedIndex < 0) selectedIndex = 0;

                string role = TxtRole?.Text ?? _selectedRecord?.Role ?? string.Empty;
                string processingType = (CmbProcessingType?.SelectedItem as ComboBoxItem)?.Content?.ToString()
                    ?? _selectedRecord?.ProcessingType
                    ?? "In-Processing";

                if (TxtChecklistTitle != null)
                {
                    TxtChecklistTitle.Text = selectedIndex switch
                    {
                        0 => "NIPR Checklist",
                        1 => "Initial Processing Checklist",
                        _ => "Role Tasks Checklist"
                    };
                }

                var (isContractor, _, needsRenewal) = _selectedRecord != null
                    ? CheckContractorExpiration(_selectedRecord)
                    : (false, 0, false);
                bool includeRenewalTicket = isContractor && needsRenewal;

                List<string> taskList = _checklistService.GetEffectiveTasks(
                    _selectedRecord,
                    selectedIndex,
                    role,
                    processingType,
                    includeRenewalTicket
                );

                var completedList = _selectedRecord != null
                    ? (processingType.Equals("Out-Processing", StringComparison.OrdinalIgnoreCase)
                        ? _selectedRecord.OutProcessingCompletedTasks
                        : _selectedRecord.InProcessingCompletedTasks)
                    : null;

                bool IsTaskCompleted(string task) =>
                    completedList != null &&
                    completedList.Any(c => string.Equals(c, task, StringComparison.OrdinalIgnoreCase));

                var visibleTasks = FilterChecklistTasks(taskList, IsTaskCompleted).ToList();

                if (visibleTasks.Count == 0 && taskList.Count > 0)
                {
                    TasksStackPanel.Children.Add(new TextBlock
                    {
                        Text = "No checklist tasks match the current filter.",
                        FontStyle = FontStyles.Italic,
                        Foreground = Brushes.DimGray,
                        Margin = new Thickness(4, 12, 4, 0)
                    });
                }

                foreach (var taskName in visibleTasks)
                {
                    string currentTask = taskName;

                    var rowGrid = new Grid
                    {
                        Margin = new Thickness(0, 4, 0, 4)
                    };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var textBlock = new TextBlock
                    {
                        Text = currentTask,
                        TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Center
                    };

                    var chk = new CheckBox
                    {
                        Content = textBlock,
                        Tag = currentTask,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 10, 0),
                        IsChecked = IsTaskCompleted(currentTask)
                    };

                    chk.Checked += TaskCheckbox_Changed;
                    chk.Unchecked += TaskCheckbox_Changed;

                    Grid.SetColumn(chk, 0);

                    bool hasAttachment = _selectedRecord != null &&
                                         _selectedRecord.TaskAttachments != null &&
                                         _selectedRecord.TaskAttachments.ContainsKey(currentTask);

                    var btnAttach = new Button
                    {
                        Content = hasAttachment ? "📁 View File" : "📎 Attach",
                        Width = 80,
                        Height = 24,
                        FontSize = 11,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = hasAttachment
                            ? new SolidColorBrush(Color.FromRgb(230, 242, 255))
                            : Brushes.White
                    };

                    btnAttach.Click += (s, e) => { HandleTaskAttachment(currentTask); };

                    Grid.SetColumn(btnAttach, 1);

                    rowGrid.Children.Add(chk);
                    rowGrid.Children.Add(btnAttach);

                    TasksStackPanel.Children.Add(rowGrid);
                }

                TasksStackPanel.UpdateLayout();
            }
            finally
            {
                _isUpdatingUI = false;
            }

            UpdateProgress();
        }

        private IEnumerable<string> FilterChecklistTasks(IEnumerable<string> tasks, Func<string, bool> isCompleted)
        {
            string query = TxtChecklistSearch?.Text?.Trim() ?? string.Empty;
            bool incompleteOnly = BtnIncompleteTasksOnly?.IsChecked == true;

            return tasks.Where(task =>
            {
                if (incompleteOnly && isCompleted(task))
                    return false;

                if (!string.IsNullOrEmpty(query) &&
                    !task.Contains(query, StringComparison.OrdinalIgnoreCase))
                    return false;

                return true;
            });
        }

        private void ChecklistFilterChanged(object sender, RoutedEventArgs e)
        {
            if (!_isInitializedUI || _isUpdatingUI) return;
            RebuildChecklistUI();
        }

        private void LoadRecordIntoForm(PersonnelRecord record)
        {
            _selectedRecord = record;
            _isUpdatingUI = true;

            try
            {
                if (TxtRecordId != null) TxtRecordId.Text = record.RecordID.ToString();
                if (TxtFirstName != null) TxtFirstName.Text = record.FirstName;
                if (TxtLastName != null) TxtLastName.Text = record.LastName;
                if (TxtRole != null) TxtRole.Text = record.Role;
                if (TxtDodId != null) TxtDodId.Text = record.DODID;
                if (TxtSupervisor != null) TxtSupervisor.Text = record.Supervisor;
                if (TxtEmail != null) TxtEmail.Text = record.Email;
                if (TxtPhone != null) TxtPhone.Text = record.Phone;
                if (TxtStatusNotes != null) TxtStatusNotes.Text = record.StatusNotes ?? string.Empty;
                if (TxtNotes != null) TxtNotes.Text = record.Notes ?? string.Empty;

                if (DpStartDate != null)
                {
                    if (DateTime.TryParse(record.StartDate, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out DateTime parsedDate) ||
                        DateTime.TryParse(record.StartDate, out parsedDate))
                    {
                        DpStartDate.SelectedDate = parsedDate;
                    }
                    else
                    {
                        DpStartDate.SelectedDate = null;
                    }
                }

                if (DateTime.TryParse(record.EndDate, out DateTime parsedEndDate))
                {
                    DpEndDate.SelectedDate = parsedEndDate;
                }
                else
                {
                    DpEndDate.SelectedDate = null;
                }

                SetComboBoxItem(CmbPersonnelType, record.PersonnelType);
                SetComboBoxItem(CmbProcessingType, record.ProcessingType);
            }
            finally
            {
                _isUpdatingUI = false;
            }

            RebuildChecklistUI();
        }

        private void SetComboBoxItem(ComboBox cmb, string value)
        {
            if (cmb == null) return;
            foreach (ComboBoxItem item in cmb.Items)
            {
                if (item.Content?.ToString()?.Equals(value, StringComparison.OrdinalIgnoreCase) == true)
                {
                    cmb.SelectedItem = item;
                    return;
                }
            }
            if (cmb.Items.Count > 0) cmb.SelectedIndex = 0;
        }

        private void SyncFormToRecord()
        {
            if (!_isInitializedUI || _isUpdatingUI) return;

            if (CmbPersonnelType == null || CmbProcessingType == null) return;

            if (_selectedRecord == null)
            {
                int newId = 1;
                if (_allRecords != null && _allRecords.Count > 0)
                {
                    var existingIds = _allRecords.Select(r => r.RecordID).OrderBy(id => id).ToList();
                    foreach (var id in existingIds)
                    {
                        if (id == newId) newId++;
                        else if (id > newId) break;
                    }
                }

                _selectedRecord = new PersonnelRecord { RecordID = newId };
                _allRecords.Add(_selectedRecord);
                if (TxtRecordId != null) TxtRecordId.Text = _selectedRecord.RecordID.ToString();
            }

            _selectedRecord.FirstName = TxtFirstName != null ? (TxtFirstName.Text?.Trim() ?? string.Empty) : string.Empty;
            _selectedRecord.LastName = TxtLastName != null ? (TxtLastName.Text?.Trim() ?? string.Empty) : string.Empty;
            _selectedRecord.PersonnelType = (CmbPersonnelType?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? string.Empty;
            _selectedRecord.Role = TxtRole != null ? (TxtRole.Text?.Trim() ?? string.Empty) : string.Empty;
            _selectedRecord.DODID = TxtDodId != null ? (TxtDodId.Text?.Trim() ?? string.Empty) : string.Empty;
            _selectedRecord.Supervisor = TxtSupervisor != null ? (TxtSupervisor.Text?.Trim() ?? string.Empty) : string.Empty;
            _selectedRecord.Email = TxtEmail != null ? (TxtEmail.Text?.Trim() ?? string.Empty) : string.Empty;
            _selectedRecord.Phone = TxtPhone != null ? (TxtPhone.Text?.Trim() ?? string.Empty) : string.Empty;
            _selectedRecord.Notes = TxtNotes != null ? (TxtNotes.Text ?? string.Empty) : string.Empty;
            _selectedRecord.StatusNotes = TxtStatusNotes != null ? (TxtStatusNotes.Text ?? string.Empty) : string.Empty;
            _selectedRecord.ProcessingType = (CmbProcessingType?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "In-Processing";

            if (DpStartDate != null && DpStartDate.SelectedDate.HasValue)
            {
                _selectedRecord.StartDate = DpStartDate.SelectedDate.Value
                    .ToString("dd-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture);
            }

            _selectedRecord.EndDate = (DpEndDate != null && DpEndDate.SelectedDate.HasValue)
                ? DpEndDate.SelectedDate.Value.ToString("dd-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture)
                : string.Empty;

            _selectedRecord.DateSaved = DateTime.Now
                .ToString("dd-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture);
        }

        private void FormInput_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isInitializedUI || _isUpdatingUI) return;
            SyncFormToRecord();
        }

        private void RoleInput_Changed(object sender, TextChangedEventArgs e)
        {
            if (!_isInitializedUI || _isUpdatingUI) return;
            SyncFormToRecord();
            if (CmbChecklistSelector?.SelectedIndex == 2) RebuildChecklistUI();
        }

        private void ProcessingType_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitializedUI || _isUpdatingUI) return;
            SyncFormToRecord();
            RebuildChecklistUI();
        }

        private void TxtStatusNotes_Changed(object sender, TextChangedEventArgs e)
        {
            if (!_isInitializedUI || _isUpdatingUI || _selectedRecord == null) return;
            _selectedRecord.StatusNotes = TxtStatusNotes.Text;
        }


        private void UpdateProgress()
        {
            if (_selectedRecord == null || TasksStackPanel == null) return;

            string role = TxtRole?.Text ?? _selectedRecord.Role ?? string.Empty;
            string processingType = (CmbProcessingType?.SelectedItem as ComboBoxItem)?.Content?.ToString()
                ?? _selectedRecord.ProcessingType
                ?? "In-Processing";

            var completedList = processingType.Equals("Out-Processing", StringComparison.OrdinalIgnoreCase)
                ? _selectedRecord.OutProcessingCompletedTasks
                : _selectedRecord.InProcessingCompletedTasks;

            completedList ??= new List<string>();

            var (isContractor, _, needsRenewal) = CheckContractorExpiration(_selectedRecord);
            bool includeRenewalTicket = isContractor && needsRenewal;

            (int Done, int Total, int Pct) EvaluateSection(int checklistIndex)
            {
                var tasks = _checklistService.GetEffectiveTasks(
                    _selectedRecord,
                    checklistIndex,
                    role,
                    processingType,
                    includeRenewalTicket
                );

                int total = tasks.Count;
                int done = tasks.Count(task =>
                    completedList.Any(doneItem => string.Equals(doneItem, task, StringComparison.OrdinalIgnoreCase)));
                int pct = total > 0 ? (int)Math.Round((double)done / total * 100) : 0;

                return (done, total, pct);
            }

            var nipr = EvaluateSection(0);
            var initial = EvaluateSection(1);
            var gis = EvaluateSection(2);

            // Aggregate distinct tasks across all 3 checklists for the overall readiness metric
            var allEffectiveTasks = new List<string>();
            for (int idx = 0; idx <= 2; idx++)
            {
                var tasksForCategory = _checklistService.GetEffectiveTasks(
                    _selectedRecord,
                    idx,
                    role,
                    processingType,
                    includeRenewalTicket
                );

                foreach (var task in tasksForCategory)
                {
                    if (!allEffectiveTasks.Any(existing => string.Equals(existing, task, StringComparison.OrdinalIgnoreCase)))
                    {
                        allEffectiveTasks.Add(task);
                    }
                }
            }

            int totalTasks = allEffectiveTasks.Count;
            int completedTasksCount = allEffectiveTasks.Count(task =>
                completedList.Any(doneItem => string.Equals(doneItem, task, StringComparison.OrdinalIgnoreCase)));

            int percentage = totalTasks > 0 ? (int)Math.Round((double)completedTasksCount / totalTasks * 100) : 0;

            if (PbProgress != null)
            {
                PbProgress.Value = percentage;
            }

            if (TxtProgressPercent != null)
            {
                TxtProgressPercent.Text = $"{percentage}% Completed ({completedTasksCount}/{totalTasks} overall)";
            }

            if (TxtChecklistBreakdown != null)
            {
                TxtChecklistBreakdown.Text =
                    $"NIPR: {nipr.Done}/{nipr.Total} ({nipr.Pct}%)  •  " +
                    $"Initial Processing: {initial.Done}/{initial.Total} ({initial.Pct}%)  •  " +
                    $"GIS: {gis.Done}/{gis.Total} ({gis.Pct}%)";
            }

            _selectedRecord.Completion = $"{percentage}%";
        }

        private void TaskCheckbox_Changed(object sender, RoutedEventArgs e)
        {
            if (_isUpdatingUI || _selectedRecord == null) return;

            if (sender is CheckBox chk)
            {
                string taskName = chk.Tag as string ?? (chk.Content as TextBlock)?.Text ?? string.Empty;
                if (string.IsNullOrEmpty(taskName)) return;

                string processingType = (CmbProcessingType?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "In-Processing";
                var completedList = processingType.Equals("Out-Processing", StringComparison.OrdinalIgnoreCase)
                    ? _selectedRecord.OutProcessingCompletedTasks
                    : _selectedRecord.InProcessingCompletedTasks;

                if (chk.IsChecked == true)
                {
                    if (!completedList.Contains(taskName)) completedList.Add(taskName);
                }
                else
                {
                    if (completedList.Contains(taskName)) completedList.Remove(taskName);
                }

                _selectedRecord.DateSaved = DateTime.Now.ToString("dd-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture);

                // Save state safely with snapshot/backup and recalculate progress bar
                SaveAllRecordsSafely();
                UpdateProgress();
            }
        }

        private void HandleTaskAttachment(string taskName)
        {
            if (_selectedRecord == null)
            {
                MessageBox.Show("Please select or save a personnel record before attaching files to tasks.", "Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string taskDir = GetPersonTaskAttachmentDirectory(_selectedRecord, createIfMissing: true);

            // Check if file is already attached; if so, open it or prompt to replace
            if (_selectedRecord.TaskAttachments.TryGetValue(taskName, out string existingPath) && System.IO.File.Exists(existingPath))
            {
                var result = MessageBox.Show($"An attachment already exists for '{taskName}':\n{System.IO.Path.GetFileName(existingPath)}\n\nClick 'Yes' to Open File, or 'No' to Replace/Upload a new one.",
                    "Task Attachment", MessageBoxButton.YesNoCancel, MessageBoxImage.Information);

                if (result == MessageBoxResult.Yes)
                {
                    Process.Start(new ProcessStartInfo { FileName = existingPath, UseShellExecute = true });
                    return;
                }
                else if (result == MessageBoxResult.Cancel)
                {
                    return;
                }
            }

            // Open file dialog to attach a new document
            var openDlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = $"Attach Document for Task: {taskName}"
            };

            if (openDlg.ShowDialog() == true)
            {
                string fileName = System.IO.Path.GetFileName(openDlg.FileName);
                string destinationPath = System.IO.Path.Combine(taskDir, fileName);

                System.IO.File.Copy(openDlg.FileName, destinationPath, true);

                // Save reference in record and persist safely
                _selectedRecord.TaskAttachments[taskName] = destinationPath;
                if (!SaveAllRecordsSafely())
                    return;

                RebuildChecklistUI();
                MessageBox.Show($"File successfully attached to '{taskName}'!", "Attachment Saved", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private int CheckAndCleanExpiredOutProcessedFiles()
        {
            if (_allRecords == null) return 0;

            string baseDir = GetTaskAttachmentsRootDirectory();
            if (!Directory.Exists(baseDir)) return 0;

            int deletedCount = 0;

            foreach (var record in _allRecords)
            {
                if (record.IsArchived && string.Equals(record.ProcessingType, "Out-Processing", StringComparison.OrdinalIgnoreCase))
                {
                    if (DateTime.TryParse(record.DateSaved, out DateTime savedDate) && (DateTime.Now - savedDate).TotalDays >= 180)
                    {
                        string personDir = GetPersonTaskAttachmentDirectory(record, createIfMissing: false);

                        if (Directory.Exists(personDir))
                        {
                            try
                            {
                                Directory.Delete(personDir, true);
                                record.TaskAttachments.Clear();
                                record.StatusNotes = string.IsNullOrEmpty(record.StatusNotes)
                                    ? $"[System] PII files purged on {DateTime.Now:dd-MMM-yyyy} (6-month retention)."
                                    : $"{record.StatusNotes} | [System] PII files purged on {DateTime.Now:dd-MMM-yyyy}.";
                                deletedCount++;
                            }
                            catch (Exception ex)
                            {
                                MessageBox.Show($"Could not delete folder for {record.FullName}: {ex.Message}", "File Access Error", MessageBoxButton.OK, MessageBoxImage.Error);
                            }
                        }
                    }
                }
            }

            if (deletedCount > 0)
            {
                SaveAllRecordsSafely();
            }

            return deletedCount;
        }



        private (bool IsSubContractor, int DaysRemaining, bool NeedsRenewal) CheckContractorExpiration(PersonnelRecord record)
        {
            if (record == null) return (false, 0, false);

            bool isSub = string.Equals(record.PersonnelType, "Sub-Contractor", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(record.PersonnelType, "Contractor", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(record.PersonnelType, "CTR", StringComparison.OrdinalIgnoreCase);

            if (!isSub)
            {
                return (false, 0, false);
            }

            if (DateTime.TryParse(record.StartDate, out DateTime startDate))
            {
                DateTime expirationDate = startDate.AddMonths(6);
                int daysRemaining = (expirationDate - DateTime.Now).Days;
                bool needsRenewal = daysRemaining <= 30;

                return (true, daysRemaining, needsRenewal);
            }

            return (true, 180, false);
        }

        private void ShowComplianceReminders()
        {
            if (_allRecords == null || _allRecords.Count == 0) return;

            var snowTicketReminders = new List<string>();
            var retentionReminders = new List<string>();

            foreach (var record in _allRecords)
            {
                // 1. Active Sub-Contractor 6-Month Amentum Account Renewal Check
                if (!record.IsArchived)
                {
                    var (isSubContractor, daysRemaining, needsRenewal) = CheckContractorExpiration(record);
                    if (isSubContractor && needsRenewal)
                    {
                        string statusText = daysRemaining < 0
                            ? $"EXPIRED ({Math.Abs(daysRemaining)} days overdue)"
                            : $"{daysRemaining} days remaining";

                        snowTicketReminders.Add($"• {record.FullName} (ID: {record.RecordID}) — {statusText} [Submit SNOW Ticket]");
                    }
                }

                // 2. Archived Out-Processed PII 6-Month Retention Check (Warn at 150+ days / 30 days before 6-month mark)
                if (record.IsArchived && string.Equals(record.ProcessingType, "Out-Processing", StringComparison.OrdinalIgnoreCase))
                {
                    if (DateTime.TryParse(record.DateSaved, out DateTime savedDate))
                    {
                        double daysArchived = (DateTime.Now - savedDate).TotalDays;
                        string personDir = GetPersonTaskAttachmentDirectory(record, createIfMissing: false);

                        // Only alert if their PII folder still exists on disk
                        if (Directory.Exists(personDir) && daysArchived >= 150)
                        {
                            int daysUntil6Months = 180 - (int)daysArchived;
                            string retentionStatus = daysUntil6Months <= 0
                                ? $"OVERDUE for deletion ({Math.Abs(daysUntil6Months)} days past 6-month mark)"
                                : $"Due for deletion in {daysUntil6Months} days";

                            retentionReminders.Add($"• {record.FullName} (ID: {record.RecordID}) — {retentionStatus}");
                        }
                    }
                }
            }

            // Build pop-up message only if there are active alerts
            if (snowTicketReminders.Count > 0 || retentionReminders.Count > 0)
            {
                var msg = new System.Text.StringBuilder();

                if (snowTicketReminders.Count > 0)
                {
                    msg.AppendLine("⚠️ SUB-CONTRACTOR AMENTUM ACCOUNT RENEWALS (SNOW TICKET NEEDED):");
                    foreach (var item in snowTicketReminders) msg.AppendLine(item);
                    msg.AppendLine();
                }

                if (retentionReminders.Count > 0)
                {
                    msg.AppendLine("🗂️ PII RETENTION DUE DATES APPROACHING / OVERDUE (Archive Tab):");
                    foreach (var item in retentionReminders) msg.AppendLine(item);
                    msg.AppendLine();
                    msg.AppendLine("Go to the 'Archive' tab and click 'Purge Expired PII (>6 Mos)' to clean up overdue folders.");
                }

                MessageBox.Show(msg.ToString().Trim(), "Personnel Compliance & Renewal Reminders", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }


        private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isInitializedUI) return;

            // Check if the newly selected tab is the Archive tab (Index 2)
            if (MainTabs.SelectedIndex == 2)
            {
                LoadArchiveGrid();
            }
        }

        private void BtnRefreshArchive_Click(object sender, RoutedEventArgs e)
        {
            LoadArchiveGrid();
        }

        internal void CheckPiiRetentionOnStartup()
        {
            var expiredRecords = GetExpiredOutProcessedRecords(180);
            if (expiredRecords.Count == 0) return;

            var namesPreview = string.Join(", ", expiredRecords.Take(5).Select(r => r.FullName));
            if (expiredRecords.Count > 5)
            {
                namesPreview += $" (+{expiredRecords.Count - 5} more)";
            }

            var prompt = MessageBox.Show(
                $"{expiredRecords.Count} archived out-processed record(s) have reached or exceeded the 180-day PII retention limit:\n{namesPreview}\n\nWould you like to purge their local attachment folders now?",
                "PII Retention Notice",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (prompt == MessageBoxResult.Yes)
            {
                int purgedCount = PurgeExpiredAttachmentFolders(expiredRecords);
                LoadArchiveGrid();
                MessageBox.Show($"PII cleanup complete. {purgedCount} record(s) processed.", "Purge Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }


        private bool _isAdminMode = false;

        private string? _selectedChecklistTask;

        private void UpdateAdminModeUI()
        {
            if (MenuAdminMode != null)
                MenuAdminMode.IsChecked = _isAdminMode;

            if (BtnAddTask != null) BtnAddTask.IsEnabled = _isAdminMode;
            if (BtnEditTask != null) BtnEditTask.IsEnabled = _isAdminMode;
            if (BtnDeleteTask != null) BtnDeleteTask.IsEnabled = _isAdminMode;
            if (BtnReorderTask != null) BtnReorderTask.IsEnabled = _isAdminMode;
            if (BtnResetChecklist != null) BtnResetChecklist.IsEnabled = _isAdminMode;
            if (BtnChangeAdminPwd != null) BtnChangeAdminPwd.IsEnabled = _isAdminMode;
            if (BtnViewAuditLog != null) BtnViewAuditLog.IsEnabled = _isAdminMode;

            if (AdminModeBanner != null)
                AdminModeBanner.Visibility = _isAdminMode ? Visibility.Visible : Visibility.Collapsed;
            
            if (BtnChangeAdminPwd != null) BtnChangeAdminPwd.IsEnabled = _isAdminMode;
            if (BtnViewAuditLog != null) BtnViewAuditLog.IsEnabled = _isAdminMode;

            if (MainAppWindow != null)
            {
                if (_isAdminMode)
                {
                    MainAppWindow.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#6998F5"));
                    MainAppWindow.Title = "Personnel Processing System [ADMIN MODE]";
                }
                else
                {
                    MainAppWindow.Background = SystemColors.WindowBrush;
                    MainAppWindow.Title = "Personnel Processing System";
                }
            }
        }

        // SHA-256 hash of ("PersonnelAdminSalt:" + password).
        // Replace this hash string with your own generated SHA-256 hex hash before building.
        private const string AdminPasswordSalt = "PersonnelAdminSalt:";
        private const string DefaultAdminPasswordSha256Hex = "B01185D3AEB5DBA255E297FCBDB2E3469469243E498E7D3B878FE46C2B8AEDA5";

        private const int MaxFailedAdminAttempts = 5;
        private int _failedAdminAttempts = 0;

        private string GetSharedDataFolder()
        {
            string? dbFolder = !string.IsNullOrWhiteSpace(_service?.CurrentCsvPath)
                ? Path.GetDirectoryName(_service.CurrentCsvPath)
                : null;

            string targetFolder = !string.IsNullOrWhiteSpace(dbFolder) && Directory.Exists(dbFolder)
                ? dbFolder
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PersonnelApp");

            Directory.CreateDirectory(targetFolder);
            return targetFolder;
        }

        private void SyncAuditServiceToActiveDatabase()
        {
            _auditService = new AdminAuditService(GetSharedDataFolder());
        }

        private string GetAdminConfigFilePath()
        {
            return Path.Combine(GetSharedDataFolder(), "admin_config.json");
        }

        private string GetActiveAdminPasswordHash()
        {
            try
            {
                string path = GetAdminConfigFilePath();
                if (File.Exists(path))
                {
                    string savedHash = File.ReadAllText(path).Trim();
                    if (!string.IsNullOrWhiteSpace(savedHash))
                    {
                        return savedHash;
                    }
                }
            }
            catch
            {
                // Fall back to default hash if unreadable
            }

            return DefaultAdminPasswordSha256Hex;
        }

        private void SaveNewAdminPasswordHash(string newPassword)
        {
            string newHash = ComputeAdminPasswordHash(newPassword);
            File.WriteAllText(GetAdminConfigFilePath(), newHash);
        }

        private static string ComputeAdminPasswordHash(string password)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(AdminPasswordSalt + password);
            byte[] hash = SHA256.HashData(bytes);
            return Convert.ToHexString(hash);
        }

        private bool VerifyAdminPassword(string enteredPassword)
        {
            string enteredHash = ComputeAdminPasswordHash(enteredPassword);
            return string.Equals(enteredHash, GetActiveAdminPasswordHash(), StringComparison.OrdinalIgnoreCase);
        }

        private void MenuAdminMode_Click(object sender, RoutedEventArgs e)
        {
            if (!_isAdminMode)
            {
                if (_failedAdminAttempts >= MaxFailedAdminAttempts)
                {
                    UpdateAdminModeUI();
                    MessageBox.Show("Too many failed Admin password attempts in this session. Restart the app to try again.", "Locked", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var prompt = new Window
                {
                    Title = "Admin Authentication",
                    Width = 300,
                    Height = 145,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Owner = this,
                    ResizeMode = ResizeMode.NoResize
                };

                var stack = new StackPanel { Margin = new Thickness(12) };
                stack.Children.Add(new TextBlock { Text = "Enter Admin Password:", Margin = new Thickness(0, 0, 0, 6) });
                var pwdBox = new PasswordBox { Margin = new Thickness(0, 0, 0, 10) };
                var okBtn = new Button { Content = "Unlock", Width = 75, HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true };

                bool submitted = false;
                okBtn.Click += (_, _) => { submitted = true; prompt.Close(); };

                stack.Children.Add(pwdBox);
                stack.Children.Add(okBtn);
                prompt.Content = stack;
                prompt.ShowDialog();

                if (!submitted)
                {
                    UpdateAdminModeUI();
                    return;
                }

                string enteredHash = ComputeAdminPasswordHash(pwdBox.Password);
                byte[] actualBytes = Encoding.UTF8.GetBytes(enteredHash);
                byte[] expectedBytes = Encoding.UTF8.GetBytes(GetActiveAdminPasswordHash().ToUpperInvariant());

                bool valid = actualBytes.Length == expectedBytes.Length &&
                             CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);

                if (!valid)
                {
                    _failedAdminAttempts++;
                    UpdateAdminModeUI();
                    MessageBox.Show("Incorrect Admin password.", "Access Denied", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                _failedAdminAttempts = 0;
                _isAdminMode = true;
            }
            else
            {
                _isAdminMode = false;
            }

            UpdateAdminModeUI();
        }


        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            _concurrencyService.ReleaseLock();
            base.OnClosing(e);
        }

        private string GetEffectiveRole(PersonnelRecord? record)
        {
            string? uiRole = TxtRole?.Text?.Trim();
            if (!string.IsNullOrWhiteSpace(uiRole))
                return uiRole;

            return record?.Role?.Trim() ?? string.Empty;
        }

        private string GetEffectiveProcessingType(PersonnelRecord? record)
        {
            string? selectedCombo = (CmbProcessingType?.SelectedItem as ComboBoxItem)?.Content?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(selectedCombo))
                return selectedCombo;

            return !string.IsNullOrWhiteSpace(record?.ProcessingType)
                ? record!.ProcessingType.Trim()
                : "In-Processing";
        }

        private bool ShouldIncludeRenewalTicket(PersonnelRecord? record)
        {
            if (record == null) return false;
            var (isContractor, _, needsRenewal) = CheckContractorExpiration(record);
            return isContractor && needsRenewal;
        }

        private void RefreshAllViews(bool includeDatabaseStatus = false)
        {
            ApplyFilter();
            LoadArchiveGrid();
            if (includeDatabaseStatus)
            {
                UpdateDatabaseStatusDisplay();
            }
        }


        private static string BuildPersonFolderName(PersonnelRecord record, bool includeFirstName = true)
        {
            string safeLast = SanitizeFolderToken(record.LastName, "Record");
            if (!includeFirstName)
            {
                return $"{record.RecordID}_{safeLast}";
            }

            string safeFirst = SanitizeFolderToken(record.FirstName, string.Empty);
            string personNamePart = string.IsNullOrWhiteSpace(safeFirst)
                ? safeLast
                : $"{safeLast} {safeFirst}";

            return $"{record.RecordID}_{personNamePart}";
        }
        



        
    }
}
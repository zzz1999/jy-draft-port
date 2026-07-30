using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using JYDraftPort.Core;
using JYDraftPort.Core.Engine;
using Microsoft.Win32;

namespace JYDraftPort.App;

public partial class MainWindow : Window
{
    private readonly JsonSettingsStore _settingsStore = new();
    private readonly JianyingInstallLocator _installLocator = new();
    private readonly DraftPortWorkflow _workflow;
    private readonly DispatcherTimer _settingsSaveTimer;
    private readonly SemaphoreSlim _settingsSaveGate = new(1, 1);

    private DraftFilePair? _plaintextFiles;
    private DraftFilePair? _decryptedFiles;
    private string? _lastEncryptionOutputDirectory;
    private FrameworkElement? _pressedDragSource;
    private Point _dragStartPoint;
    private CancellationTokenSource? _operationCancellation;
    private bool _settingsLoaded;
    private bool _isBusy;
    private bool _closingForSave;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();

        _workflow = new DraftPortWorkflow(new JyDraftcProcessEngine());
        _settingsSaveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(650)
        };
        _settingsSaveTimer.Tick += SettingsSaveTimer_Tick;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = await _settingsStore.LoadAsync();

            InstallDirectoryTextBox.Text = settings.JianyingInstallDirectory;
            DraftDirectoryTextBox.Text = settings.DraftDirectory;
            EncryptionOutputTextBox.Text = UseDefaultWhenBlank(
                settings.EncryptionOutputDirectory,
                DraftPortPaths.DefaultEncryptionOutput);
            DecryptionOutputTextBox.Text = UseDefaultWhenBlank(
                settings.DecryptionOutputDirectory,
                DraftPortPaths.DefaultDecryptionOutput);

            _settingsLoaded = true;
            RefreshValidation();
            AddLog("Application settings loaded.");
            SetStatus(StatusTone.Ready, "Ready", "Select a workflow to begin.");

            if (!HasVideoEditorDll(InstallDirectoryTextBox.Text))
            {
                await DetectJianyingAsync(isAutomatic: true);
            }
        }
        catch (Exception exception)
        {
            _settingsLoaded = true;
            RefreshValidation();
            ShowError("Settings could not be loaded", exception);
        }
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        if (_isBusy)
        {
            e.Cancel = true;
            SetStatus(
                StatusTone.Warning,
                "Operation in progress",
                "Wait for the current operation to finish before closing.");
            return;
        }

        e.Cancel = true;
        if (_closingForSave)
        {
            return;
        }

        _closingForSave = true;
        _settingsSaveTimer.Stop();

        try
        {
            await SaveSettingsAsync();
        }
        catch
        {
            // SaveSettingsAsync already reports failures through the status area.
        }
        finally
        {
            _allowClose = true;
            Close();
        }
    }

    private void SharedPathTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingsLoaded)
        {
            return;
        }

        RefreshValidation();
        ScheduleSettingsSave();
        ClearEncryptionResult();

        if (ReferenceEquals(sender, DraftDirectoryTextBox))
        {
            SetDecryptionResults(null);
        }
    }

    private void OutputPathTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingsLoaded)
        {
            return;
        }

        RefreshActionAvailability();
        ScheduleSettingsSave();

        if (ReferenceEquals(sender, EncryptionOutputTextBox))
        {
            ClearEncryptionResult();
        }
        else if (ReferenceEquals(sender, DecryptionOutputTextBox))
        {
            SetDecryptionResults(null);
        }
    }

    private void BrowseInstallDirectory_Click(object sender, RoutedEventArgs e)
    {
        var selected = BrowseForFolder(
            "Select the Jianying version folder",
            InstallDirectoryTextBox.Text);
        if (selected is null)
        {
            return;
        }

        InstallDirectoryTextBox.Text = selected;
        AddLog($"Jianying version folder selected: {selected}");
    }

    private void BrowseDraftDirectory_Click(object sender, RoutedEventArgs e)
    {
        var selected = BrowseForFolder(
            "Select a Jianying draft folder",
            DraftDirectoryTextBox.Text);
        if (selected is null)
        {
            return;
        }

        DraftDirectoryTextBox.Text = selected;
        AddLog($"Draft folder selected: {selected}");
    }

    private void BrowseEncryptionOutput_Click(object sender, RoutedEventArgs e)
    {
        var selected = BrowseForFolder(
            "Select the encrypted output folder",
            EncryptionOutputTextBox.Text);
        if (selected is not null)
        {
            EncryptionOutputTextBox.Text = selected;
        }
    }

    private void BrowseDecryptionOutput_Click(object sender, RoutedEventArgs e)
    {
        var selected = BrowseForFolder(
            "Select the decrypted output folder",
            DecryptionOutputTextBox.Text);
        if (selected is not null)
        {
            DecryptionOutputTextBox.Text = selected;
        }
    }

    private async void AutoDetectButton_Click(object sender, RoutedEventArgs e)
    {
        await DetectJianyingAsync(isAutomatic: false);
    }

    private async Task DetectJianyingAsync(bool isAutomatic)
    {
        if (_isBusy)
        {
            return;
        }

        SetBusy(true);
        var installPathAtStart = NormalizePathText(InstallDirectoryTextBox.Text);
        AutoDetectButton.IsEnabled = false;
        SetInstallValidation(
            "Searching",
            ResourceBrush("WarningBrush"));
        SetStatus(
            StatusTone.Working,
            "Searching for Jianying",
            "Checking common installation locations for videoeditor.dll.");

        try
        {
            var detected = await Task.Run(_installLocator.FindBest);
            if (string.IsNullOrWhiteSpace(detected))
            {
                RefreshValidation();
                AddLog("Automatic Jianying detection found no compatible version folder.");
                SetStatus(
                    StatusTone.Warning,
                    "Jianying was not detected",
                    "Select the version folder that contains videoeditor.dll.");

                if (!isAutomatic)
                {
                    MessageBox.Show(
                        this,
                        "No Jianying version folder containing videoeditor.dll was found. Select it manually.",
                        "Jianying not found",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }

                return;
            }

            if (isAutomatic &&
                !string.Equals(
                    installPathAtStart,
                    NormalizePathText(InstallDirectoryTextBox.Text),
                    StringComparison.OrdinalIgnoreCase))
            {
                AddLog("Automatic Jianying detection was ignored because the folder was changed manually.");
                RefreshValidation();
                return;
            }

            InstallDirectoryTextBox.Text = detected;
            AddLog($"Jianying version folder detected: {detected}");
            SetStatus(
                StatusTone.Success,
                "Jianying detected",
                "A compatible version folder is ready.");
            await SaveSettingsAsync();
        }
        catch (Exception exception)
        {
            RefreshValidation();
            ShowError("Jianying detection failed", exception, showDialog: !isAutomatic);
        }
        finally
        {
            SetBusy(false);
            AutoDetectButton.IsEnabled = true;
            RefreshActionAvailability();
        }
    }

    private void BrowsePlaintextFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select both editable draft JSON files",
            Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true,
            AddExtension = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            SelectPlaintextFiles(dialog.FileNames);
        }
    }

    private void EncryptDropZone_DragEnter(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void EncryptDropZone_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
        {
            SetStatus(
                StatusTone.Warning,
                "Unsupported drop",
                "Drop two local JSON files.");
            return;
        }

        SelectPlaintextFiles(paths);
    }

    private void SelectPlaintextFiles(IEnumerable<string> paths)
    {
        try
        {
            var pair = DraftFileClassifier.CreatePair(paths);
            _plaintextFiles = pair;
            ClearEncryptionResult();

            EncryptContentNameText.Text = Path.GetFileName(pair.ContentPath);
            EncryptContentPathText.Text = pair.ContentPath;
            EncryptContentPathText.ToolTip = pair.ContentPath;
            EncryptMetaNameText.Text = Path.GetFileName(pair.MetaInfoPath);
            EncryptMetaPathText.Text = pair.MetaInfoPath;
            EncryptMetaPathText.ToolTip = pair.MetaInfoPath;
            EncryptDropZone.BorderBrush = ResourceBrush("SuccessBrush");
            EncryptDropZone.Background = ResourceBrush("SuccessSoftBrush");

            AddLog(
                $"Editable pair selected: {Path.GetFileName(pair.ContentPath)}, " +
                $"{Path.GetFileName(pair.MetaInfoPath)}");
            SetStatus(
                StatusTone.Success,
                "Editable pair ready",
                "Both files were recognized by name.");
            RefreshActionAvailability();
        }
        catch (DraftFileSelectionException exception)
        {
            ClearPlaintextFiles();
            AddLog($"File selection rejected: {exception.Message}");
            SetStatus(StatusTone.Error, "File selection is incomplete", exception.Message);
            MessageBox.Show(
                this,
                exception.Message,
                "Select two draft files",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (Exception exception)
        {
            ClearPlaintextFiles();
            ShowError("The selected files could not be used", exception);
        }
    }

    private void ClearPlaintextFiles()
    {
        _plaintextFiles = null;
        ClearEncryptionResult();
        EncryptContentNameText.Text = "Content file not selected";
        EncryptContentPathText.Text = "Waiting for draft_content JSON";
        EncryptContentPathText.ToolTip = null;
        EncryptMetaNameText.Text = "Metadata file not selected";
        EncryptMetaPathText.Text = "Waiting for draft_meta_info JSON";
        EncryptMetaPathText.ToolTip = null;
        EncryptDropZone.BorderBrush = ResourceBrush("BorderStrongBrush");
        EncryptDropZone.Background = ResourceBrush("SurfaceMutedBrush");
        RefreshActionAvailability();
    }

    private async void EncryptButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBuildEncryptRequest(out var request, out var validationError))
        {
            ShowValidationMessage(validationError);
            return;
        }

        var confirmation = MessageBox.Show(
            this,
            "This will replace draft_content.json and draft_meta_info.json in the selected " +
            "draft folder. Existing files are backed up automatically.\n\nContinue?",
            "Encrypt and install",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        SetBusy(true);
        _operationCancellation = new CancellationTokenSource();
        CancelOperationButton.IsEnabled = true;
        CancelOperationButton.Visibility = Visibility.Visible;
        ClearEncryptionResult();

        try
        {
            await SaveSettingsAsync();
            AddLog("Encryption and installation started.");
            SetStatus(
                StatusTone.Working,
                "Encrypting draft",
                "Creating verified encrypted files and installing the canonical pair.");

            var result = await _workflow.EncryptAndInstallAsync(
                request,
                _operationCancellation.Token);

            _lastEncryptionOutputDirectory =
                Path.GetDirectoryName(result.OutputFiles.ContentPath);
            EncryptResultDetailText.Text = _lastEncryptionOutputDirectory;
            EncryptResultDetailText.ToolTip = _lastEncryptionOutputDirectory;
            EncryptResultPanel.Visibility = Visibility.Visible;

            var backupMessage = string.IsNullOrWhiteSpace(result.BackupDirectory)
                ? "No existing files required a backup."
                : $"Backup: {result.BackupDirectory}";
            AddLog($"Encryption completed. {backupMessage}");
            SetStatus(
                StatusTone.Success,
                "Encryption completed",
                "The encrypted pair was saved and installed successfully.");
            RefreshValidation();
        }
        catch (OperationCanceledException)
        {
            AddLog("Encryption was canceled.");
            SetStatus(StatusTone.Warning, "Encryption canceled", "No further work was performed.");
        }
        catch (Exception exception)
        {
            ShowError("Encryption failed", exception);
        }
        finally
        {
            _operationCancellation.Dispose();
            _operationCancellation = null;
            CancelOperationButton.Visibility = Visibility.Collapsed;
            SetBusy(false);
        }
    }

    private async void DecryptButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBuildDecryptRequest(out var request, out var validationError))
        {
            ShowValidationMessage(validationError);
            return;
        }

        SetBusy(true);
        _operationCancellation = new CancellationTokenSource();
        CancelOperationButton.IsEnabled = true;
        CancelOperationButton.Visibility = Visibility.Visible;
        SetDecryptionResults(null);

        try
        {
            await SaveSettingsAsync();
            AddLog("Decryption started.");
            SetStatus(
                StatusTone.Working,
                "Decrypting draft",
                "Reading the canonical encrypted files from the selected draft folder.");

            var result = await _workflow.DecryptAsync(
                request,
                _operationCancellation.Token);

            SetDecryptionResults(result.OutputFiles);
            AddLog(
                $"Decryption completed: {Path.GetFileName(result.OutputFiles.ContentPath)}, " +
                $"{Path.GetFileName(result.OutputFiles.MetaInfoPath)}");
            SetStatus(
                StatusTone.Success,
                "Decryption completed",
                "The two files are ready to drag into a browser.");
        }
        catch (OperationCanceledException)
        {
            AddLog("Decryption was canceled.");
            SetStatus(StatusTone.Warning, "Decryption canceled", "No further work was performed.");
        }
        catch (Exception exception)
        {
            ShowError("Decryption failed", exception);
        }
        finally
        {
            _operationCancellation.Dispose();
            _operationCancellation = null;
            CancelOperationButton.Visibility = Visibility.Collapsed;
            SetBusy(false);
        }
    }

    private void ResultDragSource_PreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || _decryptedFiles is null)
        {
            return;
        }

        _pressedDragSource = element;
        _dragStartPoint = e.GetPosition(this);
    }

    private void Window_PreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        _pressedDragSource = null;
    }

    private void Window_PreviewMouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        _pressedDragSource = null;
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        _pressedDragSource = null;
    }

    private void ResultDragSource_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            sender is not FrameworkElement element ||
            !ReferenceEquals(element, _pressedDragSource) ||
            _decryptedFiles is null)
        {
            return;
        }

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _pressedDragSource = null;
        var paths = ReferenceEquals(element, CombinedResultDragCard)
            ? new[] { _decryptedFiles.ContentPath, _decryptedFiles.MetaInfoPath }
            : ReferenceEquals(element, ContentResultDragCard)
                ? new[] { _decryptedFiles.ContentPath }
                : new[] { _decryptedFiles.MetaInfoPath };

        StartNativeFileDrag(element, paths);
        e.Handled = true;
    }

    private void StartNativeFileDrag(DependencyObject source, IReadOnlyCollection<string> paths)
    {
        try
        {
            var normalized = paths
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var missing = normalized.FirstOrDefault(path => !File.Exists(path));
            if (missing is not null)
            {
                throw new FileNotFoundException(
                    "A decrypted file no longer exists. Run decryption again.",
                    missing);
            }

            var fileDropList = new StringCollection();
            fileDropList.AddRange(normalized);
            var data = new DataObject();
            data.SetFileDropList(fileDropList);

            AddLog($"Native file drag started for {normalized.Length} file(s).");
            DragDrop.DoDragDrop(source, data, DragDropEffects.Copy);
        }
        catch (Exception exception)
        {
            ShowError("The files could not be dragged", exception);
        }
    }

    private void OpenEncryptionOutput_Click(object sender, RoutedEventArgs e)
    {
        OpenFolder(
            _lastEncryptionOutputDirectory ??
            EncryptionOutputTextBox.Text);
    }

    private void OpenDecryptionOutput_Click(object sender, RoutedEventArgs e)
    {
        OpenFolder(DecryptionOutputTextBox.Text);
    }

    private void CancelOperationButton_Click(object sender, RoutedEventArgs e)
    {
        if (_operationCancellation is null)
        {
            return;
        }

        CancelOperationButton.IsEnabled = false;
        _operationCancellation.Cancel();
        AddLog("Cancellation requested.");
        SetStatus(
            StatusTone.Working,
            "Canceling operation",
            "Waiting for the backend process to stop safely.");
    }

    private void OpenFolder(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(NormalizePathText(path));
            Directory.CreateDirectory(fullPath);
            Process.Start(new ProcessStartInfo
            {
                FileName = fullPath,
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            ShowError("The output folder could not be opened", exception);
        }
    }

    private bool TryBuildEncryptRequest(
        out EncryptDraftRequest request,
        out string validationError)
    {
        request = null!;
        if (_plaintextFiles is null)
        {
            validationError = "Select both editable draft JSON files.";
            return false;
        }

        if (!TryGetCommonDirectories(
                out var installDirectory,
                out var draftDirectory,
                out validationError))
        {
            return false;
        }

        if (!TryGetOutputDirectory(
                EncryptionOutputTextBox.Text,
                "encrypted output",
                out var outputDirectory,
                out validationError))
        {
            return false;
        }

        request = new EncryptDraftRequest(
            _plaintextFiles,
            installDirectory,
            draftDirectory,
            outputDirectory);
        validationError = string.Empty;
        return true;
    }

    private bool TryBuildDecryptRequest(
        out DecryptDraftRequest request,
        out string validationError)
    {
        request = null!;
        if (!TryGetCommonDirectories(
                out var installDirectory,
                out var draftDirectory,
                out validationError))
        {
            return false;
        }

        var missingName = new[]
            {
                DraftFileNames.ContentEncrypted,
                DraftFileNames.MetaInfoEncrypted
            }
            .FirstOrDefault(name => !File.Exists(Path.Combine(draftDirectory, name)));
        if (missingName is not null)
        {
            validationError = $"The selected draft folder does not contain {missingName}.";
            return false;
        }

        if (!TryGetOutputDirectory(
                DecryptionOutputTextBox.Text,
                "decrypted output",
                out var outputDirectory,
                out validationError))
        {
            return false;
        }

        request = new DecryptDraftRequest(
            installDirectory,
            draftDirectory,
            outputDirectory);
        validationError = string.Empty;
        return true;
    }

    private bool TryGetCommonDirectories(
        out string installDirectory,
        out string draftDirectory,
        out string validationError)
    {
        installDirectory = string.Empty;
        draftDirectory = string.Empty;

        if (!TryNormalizeDirectory(
                InstallDirectoryTextBox.Text,
                out installDirectory))
        {
            validationError = "Select a valid Jianying version folder.";
            return false;
        }

        var dllPath = Path.Combine(installDirectory, "videoeditor.dll");
        if (!File.Exists(dllPath))
        {
            validationError =
                "The Jianying version folder must contain videoeditor.dll.";
            return false;
        }

        if (!TryNormalizeDirectory(DraftDirectoryTextBox.Text, out draftDirectory) ||
            !Directory.Exists(draftDirectory))
        {
            validationError = "Select an existing Jianying draft folder.";
            return false;
        }

        validationError = string.Empty;
        return true;
    }

    private static bool TryGetOutputDirectory(
        string value,
        string label,
        out string outputDirectory,
        out string validationError)
    {
        if (!TryNormalizeDirectory(value, out outputDirectory))
        {
            validationError = $"Select a valid {label} folder.";
            return false;
        }

        validationError = string.Empty;
        return true;
    }

    private void RefreshValidation()
    {
        var installPath = NormalizePathText(InstallDirectoryTextBox.Text);
        if (HasVideoEditorDll(installPath))
        {
            SetInstallValidation(
                "Ready",
                ResourceBrush("SuccessBrush"));
        }
        else if (Directory.Exists(installPath))
        {
            SetInstallValidation(
                "DLL missing",
                ResourceBrush("DangerBrush"));
        }
        else
        {
            SetInstallValidation(
                "Not selected",
                ResourceBrush("TextSecondaryBrush"));
        }

        var draftPath = NormalizePathText(DraftDirectoryTextBox.Text);
        if (!Directory.Exists(draftPath))
        {
            SetDraftValidation(
                "Not selected",
                ResourceBrush("TextSecondaryBrush"));
        }
        else if (HasCanonicalEncryptedPair(draftPath))
        {
            SetDraftValidation(
                "Encrypted pair found",
                ResourceBrush("SuccessBrush"));
        }
        else
        {
            SetDraftValidation(
                "Folder ready",
                ResourceBrush("WarningBrush"));
        }

        RefreshActionAvailability();
    }

    private void RefreshActionAvailability()
    {
        if (!_settingsLoaded)
        {
            return;
        }

        var installReady = HasVideoEditorDll(InstallDirectoryTextBox.Text);
        var draftPath = NormalizePathText(DraftDirectoryTextBox.Text);
        var draftReady = Directory.Exists(draftPath);
        var encryptionOutputReady = TryNormalizeDirectory(
            EncryptionOutputTextBox.Text,
            out _);
        var decryptionOutputReady = TryNormalizeDirectory(
            DecryptionOutputTextBox.Text,
            out _);

        EncryptButton.IsEnabled =
            !_isBusy &&
            installReady &&
            draftReady &&
            encryptionOutputReady &&
            _plaintextFiles is not null;
        DecryptButton.IsEnabled =
            !_isBusy &&
            installReady &&
            draftReady &&
            decryptionOutputReady &&
            HasCanonicalEncryptedPair(draftPath);
    }

    private void SetInstallValidation(string text, Brush foreground)
    {
        InstallValidationText.Text = text;
        InstallValidationText.Foreground = foreground;
    }

    private void SetDraftValidation(string text, Brush foreground)
    {
        DraftValidationText.Text = text;
        DraftValidationText.Foreground = foreground;
    }

    private void SetDecryptionResults(DraftFilePair? pair)
    {
        _decryptedFiles = pair;
        var hasResults = pair is not null;
        DecryptEmptyState.Visibility = hasResults
            ? Visibility.Collapsed
            : Visibility.Visible;
        DecryptResultsContent.Visibility = hasResults
            ? Visibility.Visible
            : Visibility.Collapsed;
        OpenDecryptionOutputButton.IsEnabled = hasResults;

        if (pair is null)
        {
            return;
        }

        DecryptedContentNameText.Text = Path.GetFileName(pair.ContentPath);
        DecryptedContentPathText.Text = pair.ContentPath;
        DecryptedContentPathText.ToolTip = pair.ContentPath;
        DecryptedMetaNameText.Text = Path.GetFileName(pair.MetaInfoPath);
        DecryptedMetaPathText.Text = pair.MetaInfoPath;
        DecryptedMetaPathText.ToolTip = pair.MetaInfoPath;
    }

    private void ClearEncryptionResult()
    {
        _lastEncryptionOutputDirectory = null;
        EncryptResultPanel.Visibility = Visibility.Collapsed;
        EncryptResultDetailText.Text = string.Empty;
        EncryptResultDetailText.ToolTip = null;
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        WorkspaceSettingsPanel.IsEnabled = !busy;
        MainTabs.IsEnabled = !busy;
        HeaderProgressBar.Visibility = busy
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshActionAvailability();
    }

    private void ScheduleSettingsSave()
    {
        if (!_settingsLoaded || _closingForSave)
        {
            return;
        }

        _settingsSaveTimer.Stop();
        _settingsSaveTimer.Start();
    }

    private async void SettingsSaveTimer_Tick(object? sender, EventArgs e)
    {
        _settingsSaveTimer.Stop();
        await SaveSettingsAsync();
    }

    private async Task SaveSettingsAsync()
    {
        if (!_settingsLoaded)
        {
            return;
        }

        var settings = new AppSettings
        {
            JianyingInstallDirectory =
                NormalizePathText(InstallDirectoryTextBox.Text),
            DraftDirectory =
                NormalizePathText(DraftDirectoryTextBox.Text),
            EncryptionOutputDirectory =
                NormalizePathText(EncryptionOutputTextBox.Text),
            DecryptionOutputDirectory =
                NormalizePathText(DecryptionOutputTextBox.Text)
        };

        await _settingsSaveGate.WaitAsync();
        try
        {
            await _settingsStore.SaveAsync(settings);
        }
        catch (Exception exception)
        {
            AddLog($"Settings could not be saved: {exception.Message}");
            SetStatus(
                StatusTone.Warning,
                "Settings were not saved",
                exception.Message);
        }
        finally
        {
            _settingsSaveGate.Release();
        }
    }

    private void SetStatus(
        StatusTone tone,
        string title,
        string detail)
    {
        StatusTitleText.Text = title;
        StatusDetailText.Text = detail;
        StatusDetailText.ToolTip = detail;
        StatusIndicator.Fill = tone switch
        {
            StatusTone.Success => ResourceBrush("SuccessBrush"),
            StatusTone.Warning => ResourceBrush("WarningBrush"),
            StatusTone.Error => ResourceBrush("DangerBrush"),
            StatusTone.Working => ResourceBrush("PrimaryBrush"),
            _ => ResourceBrush("TextSecondaryBrush")
        };
    }

    private void AddLog(string message)
    {
        var singleLine = string.Join(
            " ",
            message.Split(
                ['\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries |
                StringSplitOptions.TrimEntries));
        ActivityLogList.Items.Insert(
            0,
            $"{DateTime.Now:HH:mm:ss}  {singleLine}");

        while (ActivityLogList.Items.Count > 100)
        {
            ActivityLogList.Items.RemoveAt(ActivityLogList.Items.Count - 1);
        }
    }

    private void ShowValidationMessage(string message)
    {
        AddLog($"Validation blocked the operation: {message}");
        SetStatus(StatusTone.Warning, "Check the required fields", message);
        MessageBox.Show(
            this,
            message,
            "Cannot continue",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void ShowError(
        string title,
        Exception exception,
        bool showDialog = true)
    {
        var detail = GetExceptionDetail(exception);
        AddLog($"{title}: {detail}");
        SetStatus(StatusTone.Error, title, detail);

        if (showDialog)
        {
            MessageBox.Show(
                this,
                detail,
                title,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private static string GetExceptionDetail(Exception exception)
    {
        if (exception is EngineException engineException &&
            !string.IsNullOrWhiteSpace(engineException.StandardError))
        {
            return $"{engineException.Message} {engineException.StandardError.Trim()}";
        }

        return exception.Message;
    }

    private void ActivityExpander_Expanded(object sender, RoutedEventArgs e)
    {
        if (ActivityLogPanel is not null)
        {
            ActivityLogPanel.Visibility = Visibility.Visible;
        }
    }

    private void ActivityExpander_Collapsed(object sender, RoutedEventArgs e)
    {
        if (ActivityLogPanel is not null)
        {
            ActivityLogPanel.Visibility = Visibility.Collapsed;
        }
    }

    private string? BrowseForFolder(string title, string currentPath)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false
        };

        var normalized = NormalizePathText(currentPath);
        if (Directory.Exists(normalized))
        {
            dialog.InitialDirectory = normalized;
        }

        return dialog.ShowDialog(this) == true
            ? dialog.FolderName
            : null;
    }

    private Brush ResourceBrush(string resourceKey) =>
        (Brush)FindResource(resourceKey);

    private static bool HasVideoEditorDll(string path)
    {
        try
        {
            var normalized = NormalizePathText(path);
            return Directory.Exists(normalized) &&
                   File.Exists(Path.Combine(normalized, "videoeditor.dll"));
        }
        catch (Exception exception)
            when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool HasCanonicalEncryptedPair(string draftDirectory)
    {
        try
        {
            return Directory.Exists(draftDirectory) &&
                   File.Exists(Path.Combine(
                       draftDirectory,
                       DraftFileNames.ContentEncrypted)) &&
                   File.Exists(Path.Combine(
                       draftDirectory,
                       DraftFileNames.MetaInfoEncrypted));
        }
        catch (Exception exception)
            when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool TryNormalizeDirectory(string value, out string path)
    {
        try
        {
            var normalized = NormalizePathText(value);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                path = string.Empty;
                return false;
            }

            path = Path.GetFullPath(normalized);
            return true;
        }
        catch (Exception exception)
            when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            path = string.Empty;
            return false;
        }
    }

    private static string NormalizePathText(string? value) =>
        (value ?? string.Empty).Trim().Trim('"');

    private static string UseDefaultWhenBlank(string value, string defaultValue) =>
        string.IsNullOrWhiteSpace(value) ? defaultValue : value;

    private enum StatusTone
    {
        Ready,
        Working,
        Success,
        Warning,
        Error
    }
}

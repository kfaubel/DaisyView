using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using DaisyView.Models;
using Forms = System.Windows.Forms;
using DaisyView.Services;
using DaisyView.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace DaisyView.Views;

/// <summary>
/// Main application window
/// Displays file system tree view on the left and image thumbnails on the right
/// </summary>
public partial class MainWindow : Window
{
    private const int GlobalHotKeyId = 0x4441;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private static readonly uint GlobalHotKeyVirtualKey = (uint)KeyInterop.VirtualKeyFromKey(Key.D);

    private MainWindowViewModel? _viewModel;
    private bool _isInitializingAspectRatioSelector;
    private readonly DispatcherTimer _thumbnailPriorityTimer;
    private readonly DispatcherTimer _progressDialogDelayTimer;
    private readonly HashSet<string> _mergedFolderSelection = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<TreeNode> _mergedFolderNodes = new();
    private TreeNode? _lastViewedShortcut = null;
    private ProgressDialog? _currentProgressDialog;
    private HwndSource? _windowSource;
    private bool _globalHotKeyRegistered;

    public MainWindow()
    {
        InitializeComponent();
        
        _viewModel = App.Services.GetRequiredService<MainWindowViewModel>();
        DataContext = _viewModel;

        // Restore window size and position from settings
        RestoreWindowPlacement();

        // Handle window closing to clean up resources and save placement
        Closing += MainWindow_Closing;
        SourceInitialized += MainWindow_SourceInitialized;

        // Wire up events
        Loaded += MainWindow_Loaded;

        _thumbnailPriorityTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(40)
        };
        _thumbnailPriorityTimer.Tick += ThumbnailPriorityTimer_Tick;

        // Timer to delay progress dialog - only show if loading takes more than 1.5 seconds
        _progressDialogDelayTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _progressDialogDelayTimer.Tick += ProgressDialogDelayTimer_Tick;
    }

    /// <summary>
    /// Handles window closing - saves settings and cleans up resources
    /// </summary>
    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        UnregisterGlobalHotKey();

        // Unsubscribe from ViewModel events
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        }

        // Save window placement before closing (use ViewModel's settings service to avoid overwriting changes)
        _viewModel?.SettingsService.SaveWindowPlacement(
            this.Width,
            this.Height,
            this.Left,
            this.Top,
            this.WindowState.ToString());

        // Dispose the ViewModel
        _viewModel?.Dispose();
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        RegisterGlobalHotKey();
    }

    private void RegisterGlobalHotKey()
    {
        var helper = new WindowInteropHelper(this);
        _windowSource = HwndSource.FromHwnd(helper.Handle);
        _windowSource?.AddHook(WndProc);

        _globalHotKeyRegistered = RegisterHotKey(
            helper.Handle,
            GlobalHotKeyId,
            ModControl | ModAlt,
            GlobalHotKeyVirtualKey);

        if (!_globalHotKeyRegistered && _viewModel != null)
        {
            _viewModel.StatusMessage = "Global hotkey Ctrl+Alt+D is unavailable (already in use by another app).";
        }
    }

    private void UnregisterGlobalHotKey()
    {
        if (_windowSource != null)
        {
            _windowSource.RemoveHook(WndProc);
            _windowSource = null;
        }

        if (!_globalHotKeyRegistered)
            return;

        var helper = new WindowInteropHelper(this);
        UnregisterHotKey(helper.Handle, GlobalHotKeyId);
        _globalHotKeyRegistered = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmHotKey = 0x0312;
        if (msg == WmHotKey && wParam.ToInt32() == GlobalHotKeyId)
        {
            BringToForegroundFromGlobalHotKey();
            handled = true;
        }

        return IntPtr.Zero;
    }

    private void BringToForegroundFromGlobalHotKey()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        if (!IsVisible)
        {
            Show();
        }

        Activate();
        var wasTopmost = Topmost;
        Topmost = true;
        Topmost = wasTopmost;
        SetForegroundWindow(new WindowInteropHelper(this).Handle);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>
    /// Restores window size and position from saved settings
    /// </summary>
    private void RestoreWindowPlacement()
    {
        if (_viewModel?.SettingsService == null)
            return;

        try
        {
            var settingsService = _viewModel.SettingsService;
            var width = settingsService.GetWindowWidth();
            var height = settingsService.GetWindowHeight();
            var left = settingsService.GetWindowLeft();
            var top = settingsService.GetWindowTop();
            var windowState = settingsService.GetWindowState();

            // Restore window size if valid
            if (width > 0 && height > 0)
            {
                this.Width = width;
                this.Height = height;
            }

            // Restore window position only if it's reasonable
            // (positive coordinates suggest a valid saved position, not defaults)
            if (left >= 0 && top >= 0 && width > 100 && height > 100)
            {
                this.Left = left;
                this.Top = top;
            }
            else
            {
                // If no valid saved position, center the window
                this.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            // Restore window state (Normal, Maximized, or Minimized)
            if (Enum.TryParse<WindowState>(windowState, out var state))
            {
                this.WindowState = state;
            }
        }
        catch (Exception ex)
        {
            // If anything goes wrong, just use defaults
            System.Diagnostics.Debug.WriteLine($"Error restoring window placement: {ex.Message}");
            this.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // Register keyboard handler for F11 to start slideshow
        PreviewKeyDown += MainWindow_PreviewKeyDown;

        // Subscribe to changes in the ViewModel
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged += ViewModel_PropertyChanged;
            // Check clipboard initially
            UpdateClipboardStatus();
            // Set initial size button color
            UpdateSizeButtonColors(_viewModel.ThumbnailSize);
            InitializeAspectRatioSelector(_viewModel.ThumbnailAspectRatio);
            
            // Restore tree view width from settings
            if (_viewModel.TreeViewWidth > 0)
            {
                TreeViewColumn.Width = new GridLength(_viewModel.TreeViewWidth);
            }
        }

        ScheduleVisibleThumbnailPriorityUpdate();
    }

    /// <summary>
    /// Updates the clipboard content status in the ViewModel
    /// </summary>
    private void UpdateClipboardStatus()
    {
        if (_viewModel != null)
        {
            try
            {
                var data = System.Windows.Clipboard.GetDataObject();
                _viewModel.HasClipboardContent = data != null && data.GetDataPresent(DataFormats.FileDrop);
            }
            catch
            {
                _viewModel.HasClipboardContent = false;
            }
        }
    }

    /// <summary>
    /// Handles property changes in the ViewModel
    /// </summary>
    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.ActiveImage))
        {
            ScrollThumbnailIntoView();
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.ActiveFolder))
        {
            ScrollTreeToActiveFolder();
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.Images)
            || e.PropertyName == nameof(MainWindowViewModel.ThumbnailSizePixels)
            || e.PropertyName == nameof(MainWindowViewModel.ThumbnailHeightPixels))
        {
            ScheduleVisibleThumbnailPriorityUpdate();
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.StatusMessage))
        {
            // Monitor status message to handle progress dialog
            HandleStatusMessageChange();
        }
    }

    /// <summary>
    /// Handles status message changes - shows/hides progress dialog as needed
    /// </summary>
    private void HandleStatusMessageChange()
    {
        if (_viewModel == null)
            return;

        var statusMessage = _viewModel.StatusMessage;

        // If we're starting a folder load, start the delay timer
        if (!string.IsNullOrEmpty(statusMessage) && statusMessage.Contains("Loading folder", StringComparison.OrdinalIgnoreCase))
        {
            if (!_progressDialogDelayTimer.IsEnabled)
            {
                _progressDialogDelayTimer.Start();
            }
        }
        // If loading is complete or cancelled, hide the dialog
        else if (_currentProgressDialog != null)
        {
            _currentProgressDialog.Close();
            _currentProgressDialog = null;
        }
    }

    /// <summary>
    /// Timer tick handler - shows progress dialog if loading is still ongoing after 1.5 seconds
    /// </summary>
    private void ProgressDialogDelayTimer_Tick(object? sender, EventArgs e)
    {
        _progressDialogDelayTimer.Stop();

        if (_viewModel == null || _currentProgressDialog != null)
            return;

        var statusMessage = _viewModel.StatusMessage;

        // Only show dialog if we're still loading and it's a large folder scenario
        if (!string.IsNullOrEmpty(statusMessage) && 
            (statusMessage.Contains("Scanning", StringComparison.OrdinalIgnoreCase) ||
             statusMessage.Contains("Loading", StringComparison.OrdinalIgnoreCase)))
        {
            ShowProgressDialog();
        }
    }

    /// <summary>
    /// Shows the progress dialog for folder loading
    /// </summary>
    private void ShowProgressDialog()
    {
        if (_currentProgressDialog != null)
            return;

        _currentProgressDialog = new ProgressDialog
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        _currentProgressDialog.CancelRequested += (s, e) =>
        {
            _viewModel?.CancelFolderLoad();
        };

        _currentProgressDialog.Show();
    }

    /// <summary>
    /// Handles thumbnail panel scrolling and reprioritizes visible thumbnail generation.
    /// </summary>
    private void ThumbnailScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_viewModel == null || _viewModel.Images.Count == 0)
            return;

        if (e.VerticalChange != 0
            || e.HorizontalChange != 0
            || e.ExtentHeightChange != 0
            || e.ExtentWidthChange != 0
            || e.ViewportHeightChange != 0
            || e.ViewportWidthChange != 0)
        {
            UpdateVisibleThumbnailPriority();
        }
    }

    private void ScheduleVisibleThumbnailPriorityUpdate()
    {
        _thumbnailPriorityTimer.Stop();
        _thumbnailPriorityTimer.Start();
    }

    private void ThumbnailPriorityTimer_Tick(object? sender, EventArgs e)
    {
        _thumbnailPriorityTimer.Stop();
        UpdateVisibleThumbnailPriority();
    }

    private void UpdateVisibleThumbnailPriority()
    {
        if (_viewModel == null || _viewModel.Images.Count == 0 || ThumbnailScrollViewer == null || ThumbnailPanel == null)
            return;

        var tileWidth = Math.Max(1, _viewModel.ThumbnailSizePixels + 16);
        var tileHeight = Math.Max(1, _viewModel.ThumbnailHeightPixels + 16);
        var range = ThumbnailViewportCalculator.CalculateRange(
            tileWidth,
            tileHeight,
            ThumbnailPanel.ActualWidth,
            ThumbnailScrollViewer.VerticalOffset,
            ThumbnailScrollViewer.ViewportHeight,
            _viewModel.Images.Count,
            prefetchRows: 2);
        _viewModel.PrioritizeVisibleThumbnails(
            range.StartIndex,
            range.EndIndex);
    }

    /// <summary>
    /// Scrolls the tree view to make the active folder visible
    /// </summary>
    private void ScrollTreeToActiveFolder()
    {
        if (FolderTreeView == null)
            return;

        var activeFolder = _viewModel?.ActiveFolder;
        if (activeFolder == null)
            return;

        // Defer the scroll to after rendering
        Dispatcher.BeginInvoke(new Action(() =>
        {
            // Find the TreeViewItem for the active folder
            var item = FindTreeViewItem(FolderTreeView, activeFolder);
            if (item != null)
            {
                item.BringIntoView();
            }
        }), System.Windows.Threading.DispatcherPriority.Render);
    }

    /// <summary>
    /// Recursively finds the TreeViewItem for a given TreeNode
    /// </summary>
    private TreeViewItem? FindTreeViewItem(ItemsControl parent, TreeNode target, int depth = 0)
    {
        // Prevent infinite recursion with a reasonable depth limit
        if (depth > 50)
            return null;

        foreach (var item in parent.Items)
        {
            var container = parent.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem;
            if (container != null)
            {
                if (container.DataContext == target)
                    return container;

                // Recursively search children
                var childItem = FindTreeViewItem(container, target, depth + 1);
                if (childItem != null)
                    return childItem;
            }
        }
        return null;
    }

    /// <summary>
    /// Scrolls the thumbnail view to make the active image visible
    /// </summary>
    private void ScrollThumbnailIntoView()
    {
        if (ThumbnailPanel == null)
            return;

        var activeImage = _viewModel?.ActiveImage;
        if (activeImage == null)
            return;

        // Find the visual container for the active image
        var container = ThumbnailPanel.ItemContainerGenerator.ContainerFromItem(activeImage) as FrameworkElement;
        if (container != null)
        {
            container.BringIntoView();
            UpdateVisibleThumbnailPriority();
        }
    }

    /// <summary>
    /// Handles tree view expansion to load subfolders
    /// </summary>
    private void TreeViewItem_Expanded(object sender, RoutedEventArgs e)
    {
        if (e.Source is TreeViewItem item && item.DataContext is TreeNode node)
        {
            _viewModel?.ExpandFolder(node);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Handles tree view selection to navigate to the selected folder
    /// </summary>
    private void TreeViewItem_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        // Skip navigation if we're already in the middle of a programmatic navigation
        if (_viewModel?.IsNavigating == true)
            return;

        var viewModel = _viewModel;
        if (viewModel == null)
            return;

        if (e.NewValue is TreeNode node)
        {
            var ctrlPressed = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            if (ctrlPressed)
            {
                ToggleMergedFolderSelection(viewModel, node);
                e.Handled = true;
                return;
            }

            ClearMergedFolderSelection();
            viewModel.NavigateToFolder(node.FullPath, node, forceRescan: true);
            // Note: ActiveFolder is set via the TwoWay binding when IsActive is set
            
            // Track the last viewed shortcut so we can use it when adding folders to virtual folders
            if (node.IsShortcut)
            {
                _lastViewedShortcut = node;
            }
        }
    }

    /// <summary>
    /// When Ctrl+click starts from a normal single selection, include that selected folder
    /// as the anchor in the merged selection.
    /// </summary>
    private void PromoteAnchorFolderIntoMergedSelection(MainWindowViewModel viewModel, TreeNode clickedNode)
    {
        if (_mergedFolderSelection.Count > 0)
            return;

        var anchorNode = viewModel.ActiveFolder;
        if (anchorNode == null)
            return;

        if (string.Equals(anchorNode.FullPath, clickedNode.FullPath, StringComparison.OrdinalIgnoreCase))
            return;

        _mergedFolderSelection.Add(anchorNode.FullPath);
        anchorNode.IsMergedSelected = true;
        _mergedFolderNodes.Add(anchorNode);
    }

    private void ToggleMergedFolderSelection(MainWindowViewModel viewModel, TreeNode node)
    {
        PromoteAnchorFolderIntoMergedSelection(viewModel, node);

        if (_mergedFolderSelection.Contains(node.FullPath))
        {
            _mergedFolderSelection.Remove(node.FullPath);
            node.IsMergedSelected = false;
            _mergedFolderNodes.Remove(node);
        }
        else
        {
            _mergedFolderSelection.Add(node.FullPath);
            node.IsMergedSelected = true;
            _mergedFolderNodes.Add(node);
        }

        RefreshMergedFolderIndicators(viewModel);
        NavigateForMergedFolderSelection(viewModel, node);
    }

    private void NavigateForMergedFolderSelection(MainWindowViewModel viewModel, TreeNode fallbackNode)
    {
        if (_mergedFolderSelection.Count <= 1)
        {
            // If the merged selection only has one folder, keep behavior equivalent to normal single-folder view.
            var singlePath = _mergedFolderSelection.Count == 1 ? _mergedFolderSelection.First() : fallbackNode.FullPath;
            viewModel.NavigateToFolder(singlePath);
            return;
        }

        viewModel.NavigateToFolders(_mergedFolderSelection.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList());
    }

    private void TreeViewItem_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not TreeViewItem treeViewItem || treeViewItem.DataContext is not TreeNode node)
            return;

        // If the ContextMenu doesn't exist yet, create it
        if (treeViewItem.ContextMenu == null)
        {
            treeViewItem.ContextMenu = BuildFolderContextMenu(node);
            // Force the menu to open on first right-click
            treeViewItem.ContextMenu.PlacementTarget = treeViewItem;
            treeViewItem.ContextMenu.IsOpen = true;
            e.Handled = true;
        }
        else
        {
            // Rebuild the menu in case the node state changed (e.g., became/stopped being a shortcut)
            treeViewItem.ContextMenu = BuildFolderContextMenu(node);
        }
    }

    private ContextMenu BuildFolderContextMenu(TreeNode node)
    {
        var contextMenu = new ContextMenu();

        if (node.IsShortcut)
        {
            var openTargetItem = new MenuItem { Header = "Open target", Tag = node };
            openTargetItem.Click += FolderContextMenu_OpenTarget_Click;

            var renameItem = new MenuItem { Header = "Rename...", Tag = node };
            renameItem.Click += FolderContextMenu_RenameShortcut_Click;

            var removeItem = new MenuItem { Header = "Remove this shortcut", Tag = node };
            removeItem.Click += FolderContextMenu_RemoveShortcut_Click;

            contextMenu.Items.Add(openTargetItem);
            contextMenu.Items.Add(new Separator());
            contextMenu.Items.Add(renameItem);
            contextMenu.Items.Add(removeItem);
        }
        else
        {
            var newFolderItem = new MenuItem { Header = "New Folder", Tag = node };
            newFolderItem.Click += FolderContextMenu_NewFolder_Click;

            var addToVirtualItem = new MenuItem { Header = "Add to virtual folder...", Tag = node };
            addToVirtualItem.Click += FolderContextMenu_AddToVirtualFolder_Click;

            contextMenu.Items.Add(newFolderItem);
            contextMenu.Items.Add(addToVirtualItem);
        }

        return contextMenu;
    }

    private void FolderContextMenu_ToggleMergedSelection_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null || _viewModel.IsNavigating)
            return;

        if (sender is not MenuItem menuItem || menuItem.Tag is not TreeNode node)
            return;

        ToggleMergedFolderSelection(_viewModel, node);
    }



    private void FolderContextMenu_NewFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null || _viewModel.IsNavigating)
            return;

        if (sender is not MenuItem menuItem || menuItem.Tag is not TreeNode node)
            return;

        var folderName = Microsoft.VisualBasic.Interaction.InputBox(
            "Enter the new folder name:",
            "New Folder",
            "New Folder").Trim();

        if (string.IsNullOrWhiteSpace(folderName))
            return;

        try
        {
            var newFolderPath = _viewModel.CreateSubfolder(node, folderName);
            _viewModel.RefreshFolderNodeChildren(node);
            _viewModel.StatusMessage = $"Created folder '{Path.GetFileName(newFolderPath)}'.";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Unable to create folder: {ex.Message}", "New Folder", MessageBoxButton.OK, MessageBoxImage.Error);
            _viewModel.StatusMessage = $"Error creating folder: {ex.Message}";
        }
    }

    private void FolderContextMenu_AddToVirtualFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null || _viewModel.IsNavigating)
            return;

        if (sender is not MenuItem menuItem || menuItem.Tag is not TreeNode node)
            return;

        var selectedVirtualFolder = SelectVirtualFolder(node);
        if (string.IsNullOrWhiteSpace(selectedVirtualFolder))
            return;

        try
        {
            var shortcutPath = _viewModel.AddFolderToVirtualFolder(node.FullPath, selectedVirtualFolder);
            _viewModel.StatusMessage = $"Added shortcut '{Path.GetFileName(shortcutPath)}' to '{selectedVirtualFolder}'.";

            // Navigate to the virtual folder to show the newly added shortcut
            _viewModel.NavigateToFolder(selectedVirtualFolder);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Unable to add shortcut: {ex.Message}", "Add to virtual folder", MessageBoxButton.OK, MessageBoxImage.Error);
            _viewModel.StatusMessage = $"Error adding shortcut: {ex.Message}";
        }
    }

    private void FolderContextMenu_OpenTarget_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null || _viewModel.IsNavigating)
            return;

        if (sender is not MenuItem menuItem || menuItem.Tag is not TreeNode node || !node.IsShortcut)
            return;

        if (!Directory.Exists(node.FullPath))
        {
            MessageBox.Show(
                $"The target folder no longer exists:\n{node.FullPath}",
                "Open target",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        ClearMergedFolderSelection();
        _viewModel.NavigateToFolder(node.FullPath);
    }

    private void FolderContextMenu_RenameShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null || _viewModel.IsNavigating)
            return;

        if (sender is not MenuItem menuItem || menuItem.Tag is not TreeNode node || !node.IsShortcut)
            return;

        var newName = Microsoft.VisualBasic.Interaction.InputBox(
            "Enter a new name for this shortcut:",
            "Rename Shortcut",
            node.Name).Trim();

        if (string.IsNullOrWhiteSpace(newName) || newName == node.Name)
            return;

        try
        {
            _viewModel.RenameShortcut(node, newName);
            if (node.Parent != null)
                _viewModel.RefreshFolderNodeChildren(node.Parent);
            _viewModel.StatusMessage = $"Renamed shortcut to '{newName}'.";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Unable to rename shortcut: {ex.Message}", "Rename Shortcut", MessageBoxButton.OK, MessageBoxImage.Error);
            _viewModel.StatusMessage = $"Error renaming shortcut: {ex.Message}";
        }
    }

    private void FolderContextMenu_RemoveShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null || _viewModel.IsNavigating)
            return;

        if (sender is not MenuItem menuItem || menuItem.Tag is not TreeNode node || !node.IsShortcut)
            return;

        var result = MessageBox.Show(
            $"Remove shortcut '{node.Name}' from this virtual folder?",
            "Remove Shortcut",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
            return;

        try
        {
            _viewModel.RemoveShortcut(node);
            _mergedFolderSelection.Remove(node.FullPath);
            _mergedFolderNodes.Remove(node);
            node.IsMergedSelected = false;

            if (node.Parent != null)
            {
                _viewModel.RefreshFolderNodeChildren(node.Parent);
                _viewModel.StatusMessage = $"Removed shortcut '{node.Name}'.";

                if (ReferenceEquals(_viewModel.ActiveFolder, node))
                {
                    _viewModel.NavigateToFolder(node.Parent.FullPath);
                }
            }
            else
            {
                _viewModel.StatusMessage = $"Removed shortcut '{node.Name}'.";
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Unable to remove shortcut: {ex.Message}", "Remove Shortcut", MessageBoxButton.OK, MessageBoxImage.Error);
            _viewModel.StatusMessage = $"Error removing shortcut: {ex.Message}";
        }
    }

    private string? SelectVirtualFolder(TreeNode node)
    {
        string? startPath = null;
        
        // Priority 1: If we were recently viewing a shortcut, use the directory where the .lnk file lives
        // This is the most specific - you were viewing a shortcut and want to add another to the same Virtual folder
        if (_lastViewedShortcut?.IsShortcut == true 
                 && !string.IsNullOrWhiteSpace(_lastViewedShortcut.ShortcutFilePath))
        {
            var shortcutDir = Path.GetDirectoryName(_lastViewedShortcut.ShortcutFilePath);
            if (!string.IsNullOrWhiteSpace(shortcutDir) && Directory.Exists(shortcutDir))
            {
                startPath = shortcutDir;
            }
        }
        
        // Priority 2: Use the most-recently-visited Virtual folder
        if (string.IsNullOrWhiteSpace(startPath))
        {
            startPath = FindLastVirtualFolderPath();
        }
        
        // Priority 3: If active folder is not a shortcut but we're in a folder, use it
        if (string.IsNullOrWhiteSpace(startPath) 
            && _viewModel?.ActiveFolder?.IsShortcut == false 
            && !string.IsNullOrWhiteSpace(_viewModel.ActiveFolder.FullPath) 
            && Directory.Exists(_viewModel.ActiveFolder.FullPath))
        {
            startPath = _viewModel.ActiveFolder.FullPath;
        }
        
        // Priority 4: Fall back to parent of the right-clicked node
        if (string.IsNullOrWhiteSpace(startPath) 
            && !string.IsNullOrWhiteSpace(node.Parent?.FullPath) 
            && Directory.Exists(node.Parent.FullPath))
        {
            startPath = node.Parent.FullPath;
        }
        
        // Finally My Pictures
        if (string.IsNullOrWhiteSpace(startPath) || !Directory.Exists(startPath))
        {
            startPath = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        }

        // WORKAROUND: FolderBrowserDialog.SelectedPath selects a folder but opens at its parent.
        // To open INSIDE the Virtual folder (showing its subfolders), we need to set SelectedPath
        // to a subfolder within Virtual. Pick the first subfolder if one exists.
        string dialogPath = startPath;
        if (Directory.Exists(startPath))
        {
            try
            {
                var subfolders = Directory.GetDirectories(startPath);
                if (subfolders.Length > 0)
                {
                    // Set path to first subfolder so dialog opens in Virtual showing all subfolders
                    dialogPath = subfolders[0];
                }
            }
            catch
            {
                // If we can't enumerate subfolders, just use the original path
            }
        }

        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "Select a virtual folder to store the new shortcut",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = dialogPath
        };

        if (dialog.ShowDialog() != Forms.DialogResult.OK)
            return null;

        // Remember this selection so future calls can default back to it.
        _lastVirtualFolderPath = dialog.SelectedPath;
        return dialog.SelectedPath;
    }

    // Stores the last folder chosen in the "Add to virtual folder" dialog.
    private string? _lastVirtualFolderPath;

    /// <summary>
    /// Returns the best candidate start path for the virtual-folder picker.
    /// Priority: (1) last explicitly chosen path, (2) deepest expanded tree node whose
    /// leaf folder name is "Virtual" (case-insensitive), (3) null.
    /// </summary>
    private string? FindLastVirtualFolderPath()
    {
        // If the user already chose a folder in a previous session, start there.
        if (!string.IsNullOrWhiteSpace(_lastVirtualFolderPath) && Directory.Exists(_lastVirtualFolderPath))
            return _lastVirtualFolderPath;

        // Walk the currently loaded tree nodes looking for an expanded node whose
        // leaf name is "Virtual".
        if (_viewModel == null)
            return null;

        foreach (var root in _viewModel.RootNodes)
        {
            var found = FindVirtualNodeRecursive(root);
            if (found != null)
                return found;
        }

        return null;
    }

    private static string? FindVirtualNodeRecursive(TreeNode node)
    {
        // Only consider nodes that have already been expanded (i.e., real data was loaded).
        if (!node.IsExpanded)
            return null;

        foreach (var child in node.Children)
        {
            if (string.Equals(child.Name, "Virtual", StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(child.FullPath))
            {
                return child.FullPath;
            }

            var deeper = FindVirtualNodeRecursive(child);
            if (deeper != null)
                return deeper;
        }

        return null;
    }

    /// <summary>
    /// Handles favorite folder double-click to navigate
    /// </summary>
    private void FavoriteFolder_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox listBox && listBox.SelectedItem is string folderPath)
        {
            ClearMergedFolderSelection();
            _viewModel?.NavigateToFolder(folderPath);
        }
    }

    private void ClearMergedFolderSelection()
    {
        foreach (var mergedNode in _mergedFolderNodes)
        {
            mergedNode.IsMergedSelected = false;
        }

        _mergedFolderNodes.Clear();
        _mergedFolderSelection.Clear();
    }

    /// <summary>
    /// Rebuilds merged folder indicator state from selected paths so visuals remain in sync.
    /// </summary>
    private void RefreshMergedFolderIndicators(MainWindowViewModel viewModel)
    {
        foreach (var mergedNode in _mergedFolderNodes)
        {
            mergedNode.IsMergedSelected = false;
        }

        _mergedFolderNodes.Clear();

        if (_mergedFolderSelection.Count == 0)
            return;

        foreach (var rootNode in viewModel.RootNodes)
        {
            ApplyMergedIndicatorRecursive(rootNode);
        }
    }

    private void ApplyMergedIndicatorRecursive(TreeNode node)
    {
        if (_mergedFolderSelection.Contains(node.FullPath))
        {
            node.IsMergedSelected = true;
            _mergedFolderNodes.Add(node);
        }

        foreach (var child in node.Children)
        {
            ApplyMergedIndicatorRecursive(child);
        }
    }

    /// <summary>
    /// Handles thumbnail selection and starts slideshow on double-click.
    /// </summary>
    private void Thumbnail_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsCheckBoxClick(e.OriginalSource as DependencyObject))
            return;

        SetActiveThumbnail(sender as FrameworkElement);

        if (e.ClickCount == 2)
        {
            DismissOpenTooltip();
            OpenSlideshowWithMarkedActionPrompt();
            e.Handled = true;
        }
    }

    private void Thumbnail_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // First make the clicked tile the active one
        SetActiveThumbnail(sender as FrameworkElement);

        var image = (sender as FrameworkElement)?.DataContext as ImageFile;
        if (image == null || string.IsNullOrWhiteSpace(image.FavoriteShortcutFilePath))
            return;

        var contextMenu = new ContextMenu();
        var removeItem = new MenuItem { Header = "Remove from favorites", Tag = image };
        removeItem.Click += (s, _) =>
        {
            if (s is MenuItem menuItem && menuItem.Tag is ImageFile img && !string.IsNullOrWhiteSpace(img.FavoriteShortcutFilePath))
            {
                try
                {
                    _viewModel?.RemoveFavoriteShortcut(img.FavoriteShortcutFilePath);
                    // Refresh the current folder view
                    if (_viewModel?.ActiveFolder != null)
                        _viewModel.NavigateToFolder(_viewModel.ActiveFolder.FullPath, _viewModel.ActiveFolder);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Could not remove shortcut: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        };
        contextMenu.Items.Add(removeItem);

        contextMenu.PlacementTarget = sender as UIElement;
        contextMenu.IsOpen = true;
        e.Handled = true;
    }

    private void SetActiveThumbnail(FrameworkElement? thumbnailElement)
    {
        if (_viewModel == null)
            return;

        var image = thumbnailElement?.DataContext as ImageFile;
        if (image == null)
            return;

        foreach (var thumbnail in _viewModel.Images)
            thumbnail.IsActive = false;

        image.IsActive = true;
        _viewModel.ActiveImage = image;
    }

    private static bool IsCheckBoxClick(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is CheckBox)
                return true;

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    /// <summary>
    /// Handles keyboard input (floating toggle, fullscreen shortcuts, selection, and folder navigation)
    /// </summary>
    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        var floatingTogglePressed = key == Key.Oem6
            && (modifiers == (ModifierKeys.Control | ModifierKeys.Shift)
                || modifiers == (ModifierKeys.Control | ModifierKeys.Alt));
        if (floatingTogglePressed)
        {
            DismissOpenTooltip();
            _viewModel?.ToggleFloatingViewer();
            e.Handled = true;
        }
        else if (key == Key.F11)
        {
            DismissOpenTooltip();
            OpenSlideshowWithMarkedActionPrompt();
            e.Handled = true;
        }
        else if (key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _viewModel?.SelectAll();
            e.Handled = true;
        }
        else if (key == Key.C && modifiers == ModifierKeys.Control)
        {
            if (Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
            {
                CopyMarkedImages();
                e.Handled = true;
            }
        }
        else if (key == Key.X && modifiers == ModifierKeys.Control)
        {
            if (Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
            {
                CutMarkedImages();
                e.Handled = true;
            }
        }
        else if (key == Key.V && modifiers == ModifierKeys.Control)
        {
            if (Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
            {
                PasteFromClipboard();
                e.Handled = true;
            }
        }
        else if (key == Key.Delete && modifiers == ModifierKeys.None)
        {
            if (Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
            {
                DeleteMarkedImagesToRecycleBin();
                e.Handled = true;
            }
        }
        else if (key == Key.F && Keyboard.Modifiers == ModifierKeys.Shift)
        {
            DismissOpenTooltip();
            OpenSlideshowWithMarkedActionPrompt();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.None)
        {
            if (key == Key.Space)
            {
                _viewModel?.ToggleImageMark();
                e.Handled = true;
            }
            else if (key == Key.F)
            {
                _viewModel?.JumpToNextFavoriteFolder();
                e.Handled = true;
            }
            else if (key == Key.B)
            {
                _viewModel?.NavigateBack();
                e.Handled = true;
            }
            else
            {
                string? slot = key switch
                {
                    Key.D1 or Key.NumPad1 => "1",
                    Key.D2 or Key.NumPad2 => "2",
                    Key.D3 or Key.NumPad3 => "3",
                    Key.D4 or Key.NumPad4 => "4",
                    Key.D5 or Key.NumPad5 => "5",
                    Key.D6 or Key.NumPad6 => "6",
                    Key.D7 or Key.NumPad7 => "7",
                    Key.D8 or Key.NumPad8 => "8",
                    Key.D9 or Key.NumPad9 => "9",
                    Key.D0 or Key.NumPad0 => "0",
                    _ => null
                };
                if (slot != null)
                {
                    _viewModel?.AddToFavoritesSlot(slot);
                    e.Handled = true;
                }
            }
        }
    }

    /// <summary>
    /// Handles toolbar slideshow button click.
    /// </summary>
    private void StartSlideshowButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSlideshowWithMarkedActionPrompt();
    }

    /// <summary>
    /// Handles toolbar floating viewer button click.
    /// </summary>
    private void OpenFloatingViewerButton_Click(object sender, RoutedEventArgs e)
    {
        DismissOpenTooltip();
        _viewModel?.OpenFloatingViewer();
    }

    /// <summary>
    /// Opens slideshow and then prompts for what to do with marked images.
    /// </summary>
    private void OpenSlideshowWithMarkedActionPrompt()
    {
        if (_viewModel == null)
            return;

        DismissOpenTooltip();
        _viewModel.OpenSlideshow();

        var markedCount = _viewModel.Images.Count(i => i.IsMarked);
        if (markedCount == 0)
            return;

        var dialog = new MarkedImagesActionDialog(markedCount)
        {
            Owner = this
        };

        dialog.ShowDialog();
        switch (dialog.SelectedAction)
        {
            case MarkedImagesAction.Delete:
                DeleteMarkedImagesToRecycleBin();
                break;
            case MarkedImagesAction.Move:
                MoveMarkedImagesToFolderDialog();
                break;
            case MarkedImagesAction.MakeFavorites:
                _viewModel.AddMarkedImagesToFavorites();
                break;
            case MarkedImagesAction.LeaveMarked:
            default:
                break;
        }
    }

    /// <summary>
    /// Closes any open tooltip when slideshow is opened via keyboard (no MouseLeave fires).
    /// Walks up from Mouse.DirectlyOver to find the tooltip owner and briefly disables it.
    /// </summary>
    private static void DismissOpenTooltip()
    {
        var element = Mouse.DirectlyOver as FrameworkElement;
        while (element != null)
        {
            if (ToolTipService.GetToolTip(element) != null)
            {
                ToolTipService.SetIsEnabled(element, false);
                element.Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Input,
                    new Action(() => ToolTipService.SetIsEnabled(element, true)));
                return;
            }
            element = VisualTreeHelper.GetParent(element) as FrameworkElement;
        }
    }

    /// <summary>
    /// Handles small size button click
    /// </summary>
    private void SmallSizeButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel?.SetThumbnailSize("Small");
        UpdateSizeButtonColors("Small");
    }

    /// <summary>
    /// Handles medium size button click
    /// </summary>
    private void MediumSizeButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel?.SetThumbnailSize("Medium");
        UpdateSizeButtonColors("Medium");
    }

    /// <summary>
    /// Handles large size button click
    /// </summary>
    private void LargeSizeButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel?.SetThumbnailSize("Large");
        UpdateSizeButtonColors("Large");
    }

    /// <summary>
    /// Updates the size button colors - active size is gold, others are white
    /// </summary>
    private void UpdateSizeButtonColors(string activeSize)
    {
        if (SmallSizeButton != null)
            SmallSizeButton.Foreground = activeSize == "Small" 
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Gold)
                : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.White);

        if (MediumSizeButton != null)
            MediumSizeButton.Foreground = activeSize == "Medium"
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Gold)
                : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.White);

        if (LargeSizeButton != null)
            LargeSizeButton.Foreground = activeSize == "Large"
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Gold)
                : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.White);
    }

    /// <summary>
    /// Selects the matching aspect ratio in the toolbar combo box.
    /// </summary>
    private void InitializeAspectRatioSelector(string ratio)
    {
        if (AspectRatioComboBox == null)
            return;

        _isInitializingAspectRatioSelector = true;
        try
        {
            var match = AspectRatioComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Content?.ToString(), ratio, StringComparison.Ordinal));

            AspectRatioComboBox.SelectedItem = match ?? AspectRatioComboBox.Items[0];
        }
        finally
        {
            _isInitializingAspectRatioSelector = false;
        }
    }

    /// <summary>
    /// Handles aspect ratio changes for thumbnail layout.
    /// </summary>
    private void AspectRatioComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingAspectRatioSelector)
            return;

        if (_viewModel == null)
            return;

        if (AspectRatioComboBox?.SelectedItem is ComboBoxItem selectedItem)
        {
            var ratio = selectedItem.Content?.ToString();
            if (!string.IsNullOrWhiteSpace(ratio))
            {
                _viewModel.SetThumbnailAspectRatio(ratio);
                ScheduleVisibleThumbnailPriorityUpdate();
            }
        }
    }

    /// <summary>
    /// Handles the Copy button click - copies marked images to clipboard
    /// </summary>
    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        CopyMarkedImages();
    }

    private void CopyMarkedImages()
    {
        if (_viewModel == null)
            return;

        var markedFiles = _viewModel.Images.Where(i => i.IsMarked).Select(i => i.FilePath).ToList();
        if (markedFiles.Count == 0)
        {
            _viewModel.StatusMessage = "No images marked for copying.";
            return;
        }

        try
        {
            var fileCollection = new System.Collections.Specialized.StringCollection();
            fileCollection.AddRange(markedFiles.ToArray());
            
            var data = new DataObject();
            data.SetFileDropList(fileCollection);
            System.Windows.Clipboard.SetDataObject(data);
            
            // Clear any previously cut files - this is a copy operation
            _viewModel.CutFiles.Clear();
            
            UpdateClipboardStatus();
            _viewModel.StatusMessage = $"Copied {markedFiles.Count} image(s) to clipboard.";
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"Error copying files: {ex.Message}";
        }
    }

    /// <summary>
    /// Handles the Cut button click - cuts marked images to clipboard
    /// Linked files from shortcuts cannot be cut - only directly present files
    /// </summary>
    private void CutButton_Click(object sender, RoutedEventArgs e)
    {
        CutMarkedImages();
    }

    private void CutMarkedImages()
    {
        if (_viewModel == null)
            return;

        // Filter out files from shortcuts - they cannot be cut
        var markedFiles = _viewModel.Images
            .Where(i => i.IsMarked && !i.IsFromShortcut)
            .Select(i => i.FilePath)
            .ToList();
        
        var shortcutFilesCount = _viewModel.Images.Count(i => i.IsMarked && i.IsFromShortcut);
        
        if (markedFiles.Count == 0)
        {
            if (shortcutFilesCount > 0)
            {
                _viewModel.StatusMessage = $"Cannot cut linked files from shortcuts. {shortcutFilesCount} linked file(s) skipped.";
            }
            else
            {
                _viewModel.StatusMessage = "No images marked for cutting.";
            }
            return;
        }

        try
        {
            var fileCollection = new System.Collections.Specialized.StringCollection();
            fileCollection.AddRange(markedFiles.ToArray());
            
            var data = new DataObject();
            data.SetFileDropList(fileCollection);
            
            // Set the Preferred DropEffect to Move so File Explorer knows to delete source files after paste
            // DragDropEffects.Move = 2
            // Note: Don't dispose the MemoryStream - the clipboard needs it
            var moveEffect = new byte[] { 2, 0, 0, 0 };
            var ms = new MemoryStream(moveEffect);
            data.SetData("Preferred DropEffect", ms);
            
            System.Windows.Clipboard.SetDataObject(data, true);
            
            // Track these files for deletion after paste (for internal DaisyView paste)
            _viewModel.CutFiles.Clear();
            _viewModel.CutFiles.AddRange(markedFiles);
            
            UpdateClipboardStatus();
            var skipMessage = shortcutFilesCount > 0 ? $" ({shortcutFilesCount} linked file(s) skipped)" : "";
            _viewModel.StatusMessage = $"Cut {markedFiles.Count} image(s) to clipboard.{skipMessage}";
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"Error cutting files: {ex.Message}";
        }
    }

    /// <summary>
    /// Handles the Paste button click - pastes images from clipboard to current folder
    /// </summary>
    private void PasteButton_Click(object sender, RoutedEventArgs e)
    {
        PasteFromClipboard();
    }

    private void PasteFromClipboard()
    {
        if (_viewModel == null || _viewModel.ActiveFolder == null)
        {
            if (_viewModel != null)
            {
                _viewModel.StatusMessage = "No folder selected for pasting.";
            }
            return;
        }

        try
        {
            var data = System.Windows.Clipboard.GetDataObject();
            if (data == null || !data.GetDataPresent(DataFormats.FileDrop))
            {
                _viewModel.StatusMessage = "No files in clipboard.";
                UpdateClipboardStatus();
                return;
            }

            var files = data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0)
            {
                _viewModel.StatusMessage = "No files in clipboard.";
                UpdateClipboardStatus();
                return;
            }

            // Determine if this is a cut (move) operation
            var cutFiles = _viewModel.CutFiles.ToList();
            var isCutOperation = cutFiles.Count > 0;
            
            // Build a set of cut file paths for quick lookup (case-insensitive on Windows)
            var cutFileSet = new HashSet<string>(cutFiles, StringComparer.OrdinalIgnoreCase);

            var destFolder = _viewModel.ActiveFolder.FullPath;
            var cutFilePaths = files
                .Where(path => cutFileSet.Contains(path))
                .ToList();
            var copyFilePaths = files
                .Where(path => !cutFileSet.Contains(path))
                .ToList();

            var copyResult = MediaFileOperationService.CopyFilesToFolder(
                copyFilePaths,
                destFolder);
            var moveResult = MediaFileOperationService.MoveFilesToFolder(
                cutFilePaths,
                destFolder);
            var processedCount = copyResult.ProcessedCount + moveResult.ProcessedCount;
            var failures = copyResult.Failures
                .Concat(moveResult.Failures)
                .ToList();

            if (failures.Count > 0)
            {
                var firstFailure = failures[0];
                _viewModel.StatusMessage =
                    $"Error processing {Path.GetFileName(firstFailure.SourcePath)}: {firstFailure.Message}";
                if (isCutOperation)
                {
                    var failedCutPaths = failures
                        .Select(failure => failure.SourcePath)
                        .Where(path => cutFileSet.Contains(path))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    _viewModel.CutFiles.RemoveAll(path =>
                        !failedCutPaths.Contains(path));
                }
            }

            // Clear the cut files list and clipboard after successful move
            if (isCutOperation && failures.Count == 0)
            {
                _viewModel.CutFiles.Clear();
                System.Windows.Clipboard.Clear();
                _viewModel.StatusMessage = $"Moved {processedCount} image(s).";
            }
            else if (!isCutOperation && failures.Count == 0)
            {
                _viewModel.StatusMessage = $"Pasted {processedCount} image(s).";
            }
            
            UpdateClipboardStatus();
            _viewModel.NavigateToFolder(_viewModel.ActiveFolder.FullPath);
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"Error pasting files: {ex.Message}";
        }
    }

    /// <summary>
    /// Handles the Delete button click - moves marked images to recycle bin
    /// Linked files from shortcuts cannot be deleted - only directly present files
    /// </summary>
    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        DeleteMarkedImagesToRecycleBin();
    }

    /// <summary>
    /// Handles the Move button click - moves marked images to a chosen folder
    /// </summary>
    private void MoveButton_Click(object sender, RoutedEventArgs e)
    {
        MoveMarkedImagesToFolderDialog();
    }

    private void DeleteMarkedImagesToRecycleBin()
    {
        if (_viewModel == null)
            return;

        // Filter out files from shortcuts - they cannot be deleted
        var markedFiles = _viewModel.Images
            .Where(i => i.IsMarked && !i.IsFromShortcut)
            .Select(i => i.FilePath)
            .ToList();
        
        var shortcutFilesCount = _viewModel.Images.Count(i => i.IsMarked && i.IsFromShortcut);
        
        if (markedFiles.Count == 0)
        {
            if (shortcutFilesCount > 0)
            {
                _viewModel.StatusMessage = $"Cannot delete linked files from shortcuts. {shortcutFilesCount} linked file(s) skipped.";
            }
            else
            {
                _viewModel.StatusMessage = "No images marked for deletion.";
            }
            return;
        }

        var skipMessage = shortcutFilesCount > 0 ? $" ({shortcutFilesCount} linked file(s) will be skipped)" : "";
        var result = MessageBox.Show($"Move {markedFiles.Count} image(s) to recycle bin?{skipMessage}", "Confirm Delete", MessageBoxButton.YesNo, MessageBoxImage.Question);
        
        if (result == MessageBoxResult.Yes)
        {
            try
            {
                var deleteResult = MediaFileOperationService.DeleteFilesToRecycleBin(
                    markedFiles);

                var deletedMessage = shortcutFilesCount > 0 ? $" ({shortcutFilesCount} linked file(s) skipped)" : "";
                if (deleteResult.Failures.Count > 0)
                {
                    var firstFailure = deleteResult.Failures[0];
                    _viewModel.StatusMessage =
                        $"Error deleting {Path.GetFileName(firstFailure.SourcePath)}: {firstFailure.Message}";
                }
                else
                {
                    _viewModel.StatusMessage =
                        $"Moved {deleteResult.ProcessedCount} image(s) to recycle bin.{deletedMessage}";
                }
                _viewModel.NavigateToFolder(_viewModel.ActiveFolder?.FullPath);
            }
            catch (Exception ex)
            {
                _viewModel.StatusMessage = $"Error deleting files: {ex.Message}";
            }
        }
    }

    private void MoveMarkedImagesToFolderDialog()
    {
        if (_viewModel == null)
            return;

        var markedFiles = _viewModel.Images
            .Where(i => i.IsMarked && !i.IsFromShortcut)
            .Select(i => i.FilePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var shortcutFilesCount = _viewModel.Images.Count(i => i.IsMarked && i.IsFromShortcut);
        if (markedFiles.Count == 0)
        {
            if (shortcutFilesCount > 0)
            {
                _viewModel.StatusMessage = $"Cannot move linked files from shortcuts. {shortcutFilesCount} linked file(s) skipped.";
            }
            else
            {
                _viewModel.StatusMessage = "No images marked for move.";
            }

            return;
        }

        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "Move marked images to folder",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true
        };

        if (dialog.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath))
            return;

        var destinationFolder = dialog.SelectedPath;

        try
        {
            var moveResult = MediaFileOperationService.MoveFilesToFolder(
                markedFiles,
                destinationFolder);

            var skippedMessage = shortcutFilesCount > 0 ? $" ({shortcutFilesCount} linked file(s) skipped)" : "";
            if (moveResult.Failures.Count > 0)
            {
                var firstFailure = moveResult.Failures[0];
                _viewModel.StatusMessage =
                    $"Error moving {Path.GetFileName(firstFailure.SourcePath)}: {firstFailure.Message}";
            }
            else
            {
                _viewModel.StatusMessage =
                    $"Moved {moveResult.ProcessedCount} marked image(s).{skippedMessage}";
            }
            _viewModel.NavigateToFolder(_viewModel.ActiveFolder?.FullPath);
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"Error moving files: {ex.Message}";
        }
    }

    /// <summary>
    /// Handles Help/About button click
    /// </summary>
    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        var helpWindow = new HelpWindow();
        helpWindow.Owner = this;
        helpWindow.ShowDialog();
    }

    /// <summary>
    /// Handles GridSplitter drag completion to save the tree view width
    /// </summary>
    private void GridSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (_viewModel != null && TreeViewColumn != null)
        {
            _viewModel.TreeViewWidth = TreeViewColumn.ActualWidth;
        }
    }
}
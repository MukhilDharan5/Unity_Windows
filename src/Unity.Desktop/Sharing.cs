using System.Text.Json.Nodes;
using Unity.Core;

namespace Unity.Desktop;

public sealed partial class MainWindow
{
    private StackPanel? browserPanel;
    private readonly Stack<string> browserHistory = new();
    private string browserId = "";
    private readonly List<string> selectedFiles = [];
    private StackPanel? selectedFilesPanel;
    private bool sendingFiles;
    private ModernWindow? photoPreviewWindow;
    private long galleryGeneration;
    private int galleryImageOffset, galleryVideoOffset;
    private WrapPanel? galleryWrap;
    private Button? galleryLoadMoreButton;

    private void BuildFiles()
    {
        PageHeading("Files", "Drop files anywhere in Unity, or choose files below.");
        var send = Ui.Group(page, "Send to device", "All file types and sizes are supported. LAN uses 48 KiB chunks and Bluetooth uses 8 KiB chunks. Files arrive in Downloads/Unity on Android.");
        var choose = Ui.Button("Choose files…", () => _ = RunAsync(PickFilesAsync), true);
        Ui.AddRow(send, Ui.Row("Select files", "Each transfer stays verified with SHA-256 on its authenticated connection.", choose));
        selectedFilesPanel = Ui.Stack(8); Ui.AddRow(send, new Border { Child = selectedFilesPanel, Padding = new(16) });
        var sendSelected = Ui.Button("Send selected files", () => _ = RunAsync(SendSelectedFilesAsync), true); featureButtons.Add((sendSelected, "files"));
        Ui.AddRow(send, Ui.Row("Send selection", "Choose the destination phone in the sidebar. Failed files stay selected for an explicit retry.", sendSelected));
        RenderSelectedFiles();
        var transfers = Ui.Group(page, "Received files"); Directory.CreateDirectory(Path.Combine(host.Store.Root, "Received"));
        Ui.AddRow(transfers, Ui.Row("Unity received files", "Only complete, SHA-256 verified files are saved. Files are never opened automatically.", Ui.Button("Open folder", OpenFolder)));
        foreach (var file in new DirectoryInfo(Path.Combine(host.Store.Root, "Received")).EnumerateFiles().Where(f => !f.Name.EndsWith(".part")).OrderByDescending(f => f.CreationTimeUtc).Take(12))
            Ui.AddRow(transfers, Ui.Row(file.Name, FormatSize(file.Length)));
        var browse = Ui.Group(page, "Shared phone folder", "Only the folder approved on your phone is visible.");
        var buttons = Ui.Stack(8, true);
        buttons.Children.Add(ActionButton("Browse", "browsing", "list", () => { browserHistory.Clear(); browserId = ""; return Wire.Object(("id", "")); }, completed: RenderBrowser));
        buttons.Children.Add(Ui.Button("Back", () => { if (browserHistory.Count == 0) return; browserId = browserHistory.Pop(); _ = RunAsync(async () => RenderBrowser(await CommandAsync("browsing", "list", Wire.Object(("id", browserId))))); }));
        Ui.AddRow(browse, Ui.Row("Browse phone files", "Enable file browsing and choose a folder on Android.", buttons));
        browserPanel = Ui.Stack(8); page.Children.Add(browserPanel);
    }

    private void SelectFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            var file = new FileInfo(path);
            Wire.Require(file.Exists && Wire.SafeName(file.Name), "Choose existing files with valid Windows names");
            if (!selectedFiles.Contains(file.FullName, StringComparer.OrdinalIgnoreCase))
            {
                Wire.Require(selectedFiles.Count < 64, "Send the current selection before adding more files");
                selectedFiles.Add(file.FullName);
            }
        }
        Navigate("Files");
    }

    private void RenderSelectedFiles()
    {
        if (selectedFilesPanel == null || currentPage != "Files") return;
        selectedFilesPanel.Children.Clear();
        foreach (var path in selectedFiles.ToArray()) selectedFilesPanel.Children.Add(Ui.Row(Path.GetFileName(path), path,
            Ui.Button("Remove", () => { selectedFiles.Remove(path); RenderSelectedFiles(); })));
        if (selectedFiles.Count == 0) selectedFilesPanel.Children.Add(Ui.Text("No files selected", dim: true));
    }

    private async Task SendSelectedFilesAsync()
    {
        Wire.Require(!sendingFiles && selectedFiles.Count > 0 && selectedId != null, "Select files and a connected phone first");
        sendingFiles = true; var target = selectedId;
        try
        {
            foreach (var path in selectedFiles.ToArray())
            {
                Wire.Require(target == selectedId, "The selected phone changed; remaining files were kept");
                await TransferReceiver.SendAsync(host.Select(target!, "files"), path);
                selectedFiles.Remove(path); RenderSelectedFiles();
                activity = "Sent " + Path.GetFileName(path); ShowNotice("File sent", activity);
            }
        }
        finally { sendingFiles = false; }
    }

    private void RenderBrowser(JsonObject result)
    {
        if (browserPanel == null || currentPage != "Files") return; browserPanel.Children.Clear();
        foreach (var item in (result["entries"] as JsonArray ?? new()).OfType<JsonObject>())
        {
            var id = item.Str("id"); var directory = item.Bool("directory");
            var button = Ui.Button(directory ? "Open" : "Download", () => _ = RunAsync(async () =>
            {
                if (directory) { browserHistory.Push(browserId); browserId = id; RenderBrowser(await CommandAsync("browsing", "list", Wire.Object(("id", id)))); }
                else await CommandAsync("browsing", "get", Wire.Object(("id", id)));
            }));
            featureButtons.Add((button, "browsing")); browserPanel.Children.Add(Ui.Card(Ui.Row(item.Str("name"), directory ? "Folder" : FormatSize(item.Num("size")), button)));
        }
        if (browserPanel.Children.Count == 0) browserPanel.Children.Add(Ui.Text("This folder is empty.", dim: true));
    }

    private void BuildPhotos()
    {
        PageHeading("Photos", "Click a photo or video to view, drag to copy temporarily, or save originals into Received.");
        var refresh = Ui.Button("Refresh photos and videos", () => _ = RunAsync(() => LoadPhotosAsync(reset: true)), true);
        featureButtons.Add((refresh, "photos")); page.Children.Add(refresh);
        livePanel = Ui.Stack(14); page.Children.Add(livePanel);
        Ui.Empty(livePanel, "\uEB9F", "Your gallery is waiting", "Connect your phone and allow photo sharing, then refresh.");
        if (Can("photos")) _ = RunAsync(() => LoadPhotosAsync(reset: true));
    }

    private async Task LoadPhotosAsync(bool reset = true)
    {
        var device = selectedId; var panel = livePanel;
        if (reset)
        {
            galleryGeneration++;
            galleryImageOffset = galleryVideoOffset = 0;
            galleryWrap = null;
            galleryLoadMoreButton = null;
        }
        var generation = galleryGeneration;
        bool CurrentGallery() => device == selectedId && panel == livePanel && currentPage == "Photos" && generation == galleryGeneration;

        var query = reset
            ? Wire.Object()
            : Wire.Object(("image_offset", galleryImageOffset), ("video_offset", galleryVideoOffset));
        var result = await CommandAsync("photos", "list", query);
        if (!CurrentGallery()) return;

        var items = result["items"] as JsonArray ?? new();
        if (reset)
        {
            panel!.Children.Clear();
            if (items.Count == 0)
            {
                Ui.Empty(panel, "\uEB9F", "No shared photos", "Choose the photos Unity can access in Android permissions.");
                return;
            }
            if (!result.Bool("preview_supported")) panel.Children.Add(Ui.Text("Update the Android companion for small photo previews.", dim: true));
            galleryWrap = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
            panel.Children.Add(galleryWrap);
            galleryLoadMoreButton = Ui.Button("Load more", () => _ = RunAsync(() => LoadPhotosAsync(reset: false)));
            galleryLoadMoreButton.HorizontalAlignment = HorizontalAlignment.Left;
            featureButtons.Add((galleryLoadMoreButton, "photos"));
            panel.Children.Add(galleryLoadMoreButton);
        }

        if (galleryWrap == null) return;
        var nextImgOffset = (int)result.Num("next_image_offset", galleryImageOffset);
        var nextVidOffset = (int)result.Num("next_video_offset", galleryVideoOffset);
        var imgCount = 0;
        var vidCount = 0;

        var previews = new List<(string Id, Image Image)>();
        foreach (var item in items.OfType<JsonObject>())
        {
            var id = item.Str("id"); Wire.Require(Wire.IsHex(id, 32), "Invalid photo selection");
            var fileName = item.Str("name");
            var video = item.Str("mime").StartsWith("video/", StringComparison.Ordinal) || item.Str("kind") == "video";
            if (video) vidCount++; else imgCount++;

            var body = Ui.Stack(10); body.Width = 216;
            var image = new Image { Height = 154, Width = 216, Stretch = Stretch.UniformToFill, Source = null };
            var thumbnailFrame = Ui.MediaFrame(image); thumbnailFrame.Height = 154;
            var thumbnail = new Button { Content = thumbnailFrame, Padding = new Thickness(0), BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            AutomationProperties.SetName(thumbnail, video ? $"Play or drag {fileName}" : $"View {fileName}");
            HookPhotoDrag(thumbnail, device!, id, fileName);
            thumbnail.Click += (_, _) => _ = RunAsync(() => video ? ShowVideoAsync(device!, id, fileName) : ShowPhotoAsync(device!, id, fileName));
            body.Children.Add(thumbnail);
            previews.Add((id, image));

            var name = Ui.Text(fileName, 13, true); name.MaxHeight = 38; body.Children.Add(name);
            body.Children.Add(Ui.Text((video ? "Video · " + FormatTime(item.Num("duration")) + " · " : "") + FormatSize(item.Num("size")), 12, dim: true));

            var row1 = Ui.Stack(6, true);
            var saveBtn = Ui.Button("Save", () => _ = RunAsync(async () =>
            {
                var path = await GetPhotoOriginalAsync(device!, id);
                ShowNotice("Saved to Received", Path.GetFileName(path));
            }));
            featureButtons.Add((saveBtn, "photos")); row1.Children.Add(saveBtn);

            var copyBtn = Ui.Button("Copy", () => _ = RunAsync(async () =>
            {
                var temp = await GallerySession(device!).DownloadTemporaryFileAsync("photos", id);
                Wire.Require(device == selectedId && Can("photos") && Can("files"), "The selected phone or permissions changed");
                var paths = new System.Collections.Specialized.StringCollection { temp.Path };
                Clipboard.SetFileDropList(paths);
                ShowNotice("Temporary file copied", "Paste into File Explorer or another app; Unity cleans temporary copies automatically.");
            }));
            featureButtons.Add((copyBtn, "photos")); row1.Children.Add(copyBtn);

            var infoBtn = Ui.Button("Info", () => _ = RunAsync(async () => await ShowPhotoMetadataAsync(id, fileName)));
            featureButtons.Add((infoBtn, "photos")); row1.Children.Add(infoBtn);
            body.Children.Add(row1);

            var tile = Ui.Card(body, 12); tile.Margin = new(0, 0, 14, 14);
            galleryWrap.Children.Add(tile);
        }

        galleryImageOffset = result["next_image_offset"] != null ? nextImgOffset : galleryImageOffset + imgCount;
        galleryVideoOffset = result["next_video_offset"] != null ? nextVidOffset : galleryVideoOffset + vidCount;
        if (galleryLoadMoreButton != null)
            galleryLoadMoreButton.Visibility = result.Bool("has_more") ? Visibility.Visible : Visibility.Collapsed;

        if (!result.Bool("preview_supported")) return;
        foreach (var (id, image) in previews)
        {
            if (!CurrentGallery() || !Can("photos")) return;
            try
            {
                var preview = await CommandAsync("photos", "preview", Wire.Object(("id", id), ("edge", 256)));
                if (!CurrentGallery()) return;
                if (preview["preview"] is JsonObject p) image.Source = await BitmapAsync(Wire.Preview(p));
            }
            catch (Exception error) when (error is not OutOfMemoryException) { App.WriteLog("Photo thumbnail: " + error.Message); }
        }
    }

    private async Task ShowPhotoMetadataAsync(string itemId, string fileName)
    {
        var meta = await CommandAsync("photos", "metadata", Wire.Object(("id", itemId)));
        var lines = new List<string>();
        foreach (var (k, v) in meta)
        {
            if (v == null) continue;
            var label = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(k.Replace('_', ' '));
            lines.Add($"{label}: {v}");
        }
        var dialog = new ContentDialog
        {
            Owner = this,
            Title = fileName,
            Content = new TextBox { Text = lines.Count > 0 ? string.Join("\n", lines) : "No extended metadata returned.", IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), Background = Brushes.Transparent },
            CloseButtonText = "Close"
        };
        await dialog.ShowAsync();
    }

    private DeviceSession GallerySession(string device)
    {
        Wire.Require(device == selectedId && currentPage == "Photos" && Can("photos") && Can("files"), "Open a connected gallery with file sharing enabled");
        return host.Select(device, "photos");
    }

    private void HookPhotoDrag(Button thumbnail, string device, string item, string fileName)
    {
        Point? pressed = null;
        thumbnail.PreviewMouseLeftButtonDown += (_, e) => pressed = e.GetPosition(thumbnail);
        thumbnail.PreviewMouseLeftButtonUp += (_, _) => pressed = null;
        thumbnail.LostMouseCapture += (_, _) => pressed = null;
        thumbnail.PreviewMouseMove += (_, e) =>
        {
            if (pressed is not { } start || !thumbnail.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            var point = e.GetPosition(thumbnail);
            if (Math.Abs(point.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(point.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            pressed = null;
            thumbnail.ReleaseMouseCapture();
            e.Handled = true;
            try
            {
                Wire.Require(Wire.SafeName(fileName) && fileName.Length < 260, "This photo has an invalid Windows file name");
                var session = GallerySession(device);
                var drag = new PhotoDragData(fileName, () => session.DownloadPhotoBytesAsync(item),
                    error => DispatcherQueue.TryEnqueue(() => ShowNotice("Photo could not be copied", error.Message, true)));
                drag.Drag();
            }
            catch (Exception error) { ShowNotice("Photo could not be dragged", error.Message, true); }
        };
    }

    private Task ShowPhotoAsync(string device, string item, string fileName)
    {
        var session = GallerySession(device);
        return ShowOriginalPhotoAsync(fileName, ct => session.DownloadPhotoBytesAsync(item, ct));
    }

    private async Task ShowVideoAsync(string device, string item, string fileName)
    {
        var session = GallerySession(device);
        photoPreviewWindow?.Close();
        var popup = new ModernWindow { Owner = this, Title = fileName, Width = 720, Height = 500, MinWidth = 360, MinHeight = 280, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        photoPreviewWindow = popup;
        using var loading = new CancellationTokenSource();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Stretch = Stretch.Uniform };
        var status = Ui.Text("Loading temporary video…", 14, dim: true);
        status.HorizontalAlignment = HorizontalAlignment.Center; status.VerticalAlignment = VerticalAlignment.Center;
        var display = new Grid { Background = Ui.Brush("UnityInset") };
        display.Children.Add(player);
        display.Children.Add(status);
        var paused = false;
        Button? playPause = null;
        playPause = Ui.Button("Pause", () =>
        {
            if (paused) { player.Play(); playPause!.Content = "Pause"; }
            else { player.Pause(); playPause!.Content = "Play"; }
            paused = !paused;
        });
        playPause.IsEnabled = false;
        playPause.HorizontalAlignment = HorizontalAlignment.Right;
        playPause.Margin = new Thickness(12, 8, 12, 8);
        var layout = new DockPanel(); DockPanel.SetDock(playPause, Dock.Bottom); layout.Children.Add(playPause); layout.Children.Add(display);
        popup.Content = layout;
        string? tempPath = null;
        popup.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; popup.Close(); } };
        popup.Closed += (_, _) =>
        {
            player.Stop(); player.Close(); player.Source = null;
            popup.Content = null;
            if (photoPreviewWindow == popup) photoPreviewWindow = null;
            loading.Cancel();
            if (tempPath != null && File.Exists(tempPath)) { try { File.Delete(tempPath); } catch { } }
            closed.TrySetResult();
        };
        popup.Show();
        try
        {
            var temp = await session.DownloadTemporaryFileAsync("photos", item, loading.Token);
            tempPath = temp.Path;
            loading.Token.ThrowIfCancellationRequested();
            player.Source = new Uri(temp.Path);
            status.Visibility = Visibility.Collapsed;
            playPause.IsEnabled = true;
            player.Play();
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException) { status.Text = "Could not load video. " + error.Message; }
        await closed.Task;
    }

    private async Task ShowOriginalPhotoAsync(string fileName, Func<CancellationToken, Task<ArraySegment<byte>>> download)
    {
        photoPreviewWindow?.Close();
        var popup = new ModernWindow { Owner = this, Title = fileName, Width = 620, Height = 470, MinWidth = 320, MinHeight = 250, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        photoPreviewWindow = popup;
        using var loading = new CancellationTokenSource();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var image = new Image { Stretch = Stretch.Uniform };
        AutomationProperties.SetName(image, fileName);
        var viewer = new ScrollViewer { Content = image, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var status = Ui.Text("Loading original…", 14, dim: true);
        status.Margin = new Thickness(20); status.HorizontalAlignment = HorizontalAlignment.Center; status.VerticalAlignment = VerticalAlignment.Center;
        var display = new Grid(); display.Children.Add(viewer); display.Children.Add(status);
        var actual = false;
        Button? zoom = null;
        zoom = Ui.Button("Actual size", () =>
        {
            if (image.Source is not BitmapSource bitmap) return;
            actual = !actual;
            var dpi = VisualTreeHelper.GetDpi(popup);
            image.Width = actual ? bitmap.PixelWidth / dpi.DpiScaleX : double.NaN;
            image.Height = actual ? bitmap.PixelHeight / dpi.DpiScaleY : double.NaN;
            viewer.HorizontalScrollBarVisibility = viewer.VerticalScrollBarVisibility = actual ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            zoom!.Content = actual ? "Fit to window" : "Actual size";
        });
        zoom.IsEnabled = false; zoom.HorizontalAlignment = HorizontalAlignment.Right; zoom.Margin = new Thickness(12, 8, 12, 8);
        var layout = new DockPanel(); DockPanel.SetDock(zoom, Dock.Bottom); layout.Children.Add(zoom); layout.Children.Add(display);
        popup.Content = layout;
        popup.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; popup.Close(); } };
        popup.Closed += (_, _) =>
        {
            image.Source = null; popup.Content = null;
            if (photoPreviewWindow == popup) photoPreviewWindow = null;
            loading.Cancel(); closed.TrySetResult();
        };
        popup.Show();
        try
        {
            var bitmap = await LoadPhotoBitmapAsync(download(loading.Token), loading.Token);
            loading.Token.ThrowIfCancellationRequested();
            image.Source = bitmap;
            status.Visibility = Visibility.Collapsed; zoom.IsEnabled = true;
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException) { status.Text = "Could not open the original. " + error.Message; }
        await closed.Task;
    }

    private static async Task<BitmapSource> LoadPhotoBitmapAsync(Task<ArraySegment<byte>> original, CancellationToken ct)
    {
        var bytes = await original.ConfigureAwait(false);
        return await Task.Run(() =>
        {
            using var stream = new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count, false);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            frame.Freeze();
            return frame;
        }, ct).ConfigureAwait(false);
    }

    private async Task<string> GetPhotoOriginalAsync(string device, string item)
    {
        var session = GallerySession(device);
        var path = await session.DownloadOriginalAsync("photos", item);
        Wire.Require(device == selectedId && currentPage == "Photos" && session.Connected && Can("photos") && Can("files"), "The selected gallery or connection changed");
        return path;
    }

    private static Task<BitmapImage> BitmapAsync(byte[] bytes) => Ui.BitmapAsync(bytes);
    private static string FormatSize(long n) => n >= 1073741824 ? $"{n / 1073741824.0:0.00} GiB" : n >= 1048576 ? $"{n / 1048576.0:0.0} MiB" : n >= 1024 ? $"{n / 1024.0:0.0} KiB" : $"{n} bytes";
}

using Forge.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Component = Forge.Core.Component;

namespace Forge.App;

internal sealed partial class EditorWindow
{
    private const int FileGroupSize = 250;

    private sealed record FileGroup(FileItem Owner, int Start, int Count)
    {
        public override string ToString() => string.Format(T("FileGroup"), Start + 1, Start + Count);
    }

    private sealed record FileItem(Feature Feature, Component? Component = null, PayloadFile? File = null)
    {
        internal string Location => $"files/{Feature.Id}" + (Component is null ? "" : "/" + Component.Id)
            + (File is null ? "" : "/" + File.Id);

        public override string ToString()
        {
            if (File is not null)
                return File.Name ?? Path.GetFileName(File.Source);
            if (Component is not null)
                return Component.Directory.Length == 0 ? Component.Id : $"{Component.Id} · {Component.Directory}";
            return Feature.Title;
        }
    }

    private UIElement FilesPage()
    {
        var header = PageContent("Files", "FilesDescription");
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(header);
        var panes = new Grid { Margin = new Thickness(28, 0, 28, 16), ColumnSpacing = 18 };
        panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        Grid.SetRow(panes, 1);
        root.Children.Add(panes);

        var tree = new TreeView { SelectionMode = TreeViewSelectionMode.Single, AllowDrop = true, CanDragItems = false, CanReorderItems = false };
        AutomationProperties.SetName(tree, T("FeatureTree"));
        panes.Children.Add(tree);
        var details = new StackPanel { Spacing = 12, Padding = new Thickness(0, 0, 10, 12) };
        var detailScroll = Scroll(details);
        Grid.SetColumn(detailScroll, 1);
        panes.Children.Add(detailScroll);

        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(commands);
        commands.Children.Add(ButtonFor("AddFeature", () =>
        {
            var feature = new Feature { Id = NewId("Feat"), Title = T("NewFeature") };
            Add(Project.Features, feature);
            Navigate("Files", new FileItem(feature).Location);
        }));
        commands.Children.Add(ButtonFor("AddComponent", () =>
        {
            var feature = Current()?.Feature ?? Project.Features.FirstOrDefault();
            if (feature is null)
                return;
            var component = new Component { Id = NewId("Files") };
            Add(feature.Components, component);
            Navigate("Files", new FileItem(feature, component).Location);
        }));
        commands.Children.Add(ButtonFor("AddFiles", async () =>
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add("*");
            var files = await picker.PickMultipleFilesAsync();
            await ImportAsync(files.Select(file => file.Path).ToArray(), Current());
        }));
        commands.Children.Add(ButtonFor("AddFolder", async () =>
        {
            var picker = new FolderPicker(AppWindow.Id);
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
                await ImportAsync([folder.Path], Current());
        }));

        tree.DragOver += (_, args) =>
        {
            args.AcceptedOperation = args.DataView.Contains(StandardDataFormats.StorageItems)
                ? DataPackageOperation.Copy : DataPackageOperation.None;
        };
        tree.Drop += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                if (args.DataView.Contains(StandardDataFormats.StorageItems))
                {
                    var items = await args.DataView.GetStorageItemsAsync();
                    await GuardAsync(() => ImportAsync(items.Select(item => item.Path).ToArray(), Current()));
                }
            }
            finally
            {
                deferral.Complete();
            }
        };
        tree.Expanding += (_, args) => Expand(args.Node);
        tree.SelectionChanged += (_, _) => FillDetails();
        foreach (var feature in Project.Features)
            tree.RootNodes.Add(Node(new FileItem(feature)));

        string[] location = target?.Split('/') ?? [];
        TreeViewNode? selected = tree.RootNodes.FirstOrDefault(node => Matches(((FileItem)node.Content).Feature.Id, 1))
            ?? tree.RootNodes.FirstOrDefault();
        if (selected is not null && location.Length > 2)
        {
            Expand(selected);
            selected.IsExpanded = true;
            selected = selected.Children.FirstOrDefault(node => Matches(((FileItem)node.Content).Component!.Id, 2)) ?? selected;
            if (location.Length > 3 && ((FileItem)selected.Content).Component is not null)
            {
                Expand(selected);
                selected.IsExpanded = true;
                var selectedComponent = ((FileItem)selected.Content).Component!;
                int fileIndex = selectedComponent.Files.FindIndex(file => Matches(file.Id, 3));
                if (fileIndex >= 0)
                {
                    if (selectedComponent.Files.Count > FileGroupSize)
                    {
                        selected = selected.Children[fileIndex / FileGroupSize];
                        Expand(selected);
                        selected.IsExpanded = true;
                    }
                    selected = selected.Children[fileIndex % FileGroupSize];
                }
            }
        }
        if (selected is not null)
            tree.SelectedNode = selected;
        FillDetails();
        return root;

        bool Matches(string id, int index) => index < location.Length && string.Equals(id, location[index], StringComparison.OrdinalIgnoreCase);
        FileItem? Current() => tree.SelectedNode?.Content switch
        {
            FileItem item => item,
            FileGroup group => group.Owner,
            _ => null
        };

        void FillDetails()
        {
            details.Children.Clear();
            if (Current() is not { } item)
            {
                details.Children.Add(Paragraph(T("SelectFeature")));
                return;
            }

            var feature = item.Feature;
            var component = item.Component;
            var file = item.File;
            if (file is not null)
            {
                details.Children.Add(Field("Identifier", () => file.Id, value => file.Id = value));
                details.Children.Add(Field("SourceFile", () => file.Source, value => file.Source = value));
                details.Children.Add(Field("InstalledName", () => file.Name, value => file.Name = NullIfEmpty(value)));
                details.Children.Add(ButtonFor("Remove", () => Remove(component!.Files, file, new FileItem(feature, component))));
            }
            else if (component is not null)
            {
                details.Children.Add(Field("Identifier", () => component.Id, value => component.Id = value));
                details.Children.Add(Field("RelativeDirectory", () => component.Directory, value => component.Directory = value));
                details.Children.Add(Field("ComponentGuid", () => component.Guid?.ToString("B"),
                    value => component.Guid = value.Length == 0 ? null : Guid.TryParse(value, out var guid) ? guid : Guid.Empty, hint: "AutomaticGuid"));
                details.Children.Add(ButtonFor("Remove", () => Remove(feature.Components, component, new FileItem(feature))));
            }
            else
            {
                details.Children.Add(Field("Identifier", () => feature.Id, value => feature.Id = value));
                details.Children.Add(Field("Name", () => feature.Title, value => feature.Title = value));
                details.Children.Add(Field("Description", () => feature.Description, value => feature.Description = NullIfEmpty(value)));
                details.Children.Add(ButtonFor("Remove", () => Remove(Project.Features, feature, null)));
            }
        }
    }

    private static TreeViewNode Node(FileItem item)
    {
        bool children = item.File is null && (item.Component is null ? item.Feature.Components.Count != 0 : item.Component.Files.Count != 0);
        return new TreeViewNode { Content = item, HasUnrealizedChildren = children };
    }

    private static void Expand(TreeViewNode node)
    {
        if (!node.HasUnrealizedChildren)
            return;
        switch (node.Content)
        {
            case FileGroup group:
                AddFiles(group.Owner, group.Start, group.Count);
                break;
            case FileItem { Component: null } item:
                foreach (var component in item.Feature.Components)
                    node.Children.Add(Node(new FileItem(item.Feature, component)));
                break;
            case FileItem item when item.Component!.Files.Count > FileGroupSize:
                for (int i = 0; i < item.Component.Files.Count; i += FileGroupSize)
                {
                    int count = Math.Min(FileGroupSize, item.Component.Files.Count - i);
                    node.Children.Add(new TreeViewNode { Content = new FileGroup(item, i, count), HasUnrealizedChildren = true });
                }
                break;
            case FileItem item:
                AddFiles(item, 0, item.Component!.Files.Count);
                break;
        }
        node.HasUnrealizedChildren = false;

        void AddFiles(FileItem owner, int start, int count)
        {
            for (int i = start; i < start + count; i++)
                node.Children.Add(Node(new FileItem(owner.Feature, owner.Component, owner.Component!.Files[i])));
        }
    }

    private async Task ImportAsync(string[] paths, FileItem? item)
    {
        if (paths.Length == 0)
            return;

        SetupProject project = Project;
        Feature? feature = item?.Feature ?? project.Features.FirstOrDefault();
        Component? component = item?.Component;
        string basePath = component?.Directory ?? "";
        busy = true;
        try
        {
            var imports = await Task.Run(() => CollectFiles(paths, basePath));
            if (!ReferenceEquals(Project, project) || imports.Count == 0)
                return;
            bool newFeature = feature is null;
            feature ??= new Feature { Id = NewId("Feat"), Title = T("NewFeature") };
            var additions = new List<Component>();
            var append = new List<PayloadFile>();
            foreach (var (directory, sources) in imports)
            {
                var files = sources.Select(path => new PayloadFile { Id = NewId("File"), Source = PortablePath(path) });
                if (component is not null && string.Equals(directory, basePath, StringComparison.OrdinalIgnoreCase))
                    append.AddRange(files);
                else
                    additions.Add(new Component { Id = NewId("Files"), Directory = directory, Files = files.ToList() });
            }

            int featureIndex = project.Features.Count;
            int componentIndex = feature.Components.Count;
            int fileIndex = component?.Files.Count ?? 0;
            document.Apply(() =>
            {
                if (newFeature)
                    project.Features.Insert(featureIndex, feature);
                feature.Components.InsertRange(componentIndex, additions);
                component?.Files.InsertRange(fileIndex, append);
            }, () =>
            {
                component?.Files.RemoveRange(fileIndex, append.Count);
                feature.Components.RemoveRange(componentIndex, additions.Count);
                if (newFeature)
                    project.Features.RemoveAt(featureIndex);
            });
            Navigate("Files", new FileItem(feature, component ?? additions.FirstOrDefault()).Location);
        }
        finally
        {
            busy = false;
        }
    }

    private static Dictionary<string, List<string>> CollectFiles(string[] paths, string basePath)
    {
        var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string path in paths.Where(path => path.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Directory.Exists(path))
            {
                string parent = Path.GetDirectoryName(path) ?? path;
                foreach (string file in Directory.EnumerateFiles(path, "*", options))
                    Append(Path.Combine(basePath, Path.GetRelativePath(parent, Path.GetDirectoryName(file)!)), file);
            }
            else if (File.Exists(path))
                Append(basePath, path);
        }
        return groups;

        void Append(string directory, string file)
        {
            if (!groups.TryGetValue(directory, out var files))
                groups.Add(directory, files = []);
            files.Add(file);
        }
    }

    private void Add<T>(List<T> list, T item) =>
        document.Apply(() => list.Add(item), () => list.RemoveAt(list.Count - 1));

    private void Remove<T>(List<T> list, T item, FileItem? parent) where T : class
    {
        int position = list.FindIndex(candidate => ReferenceEquals(candidate, item));
        if (position < 0)
            return;
        document.Apply(() => list.RemoveAt(position), () => list.Insert(position, item));
        Navigate("Files", parent?.Location);
    }
}

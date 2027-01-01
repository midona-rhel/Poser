using System;
using System.Linq;
using Poser.Application.Input;
using Poser.Domain.Identity;
using Poser.UI.Views;
using Poser.UI.Widgets;

namespace Poser.UI;

public partial class MainWindow
{
    private void DrawShellMenu()
    {
        const string id = "##toolbar-menu";
        if (_pendingMenu is { } menu)
        {
            _pendingMenu = null;
            _shellMenuItems = MenuItems(menu);
            FloatingMenu.Open(id, _shellMenuAnchor, _shellMenuItems, FloatingMenu.MeasureWidth(_shellMenuItems));
        }
        if (!FloatingMenu.IsOpen(id)) return;
        int clicked = FloatingMenu.Draw(id);
        if (clicked >= 0) _shellMenuItems[clicked].OnInvoke?.Invoke();
        int child = FloatingMenu.ConsumeSubmenuClick(out int parent);
        if (child >= 0 && parent >= 0)
            _shellMenuItems[parent].SubmenuItems![child].OnInvoke?.Invoke();
    }

    private ContextMenuItem[] MenuItems(string menu)
    {
        var tools = _vm.Tools?.Invoke();
        ContextMenuItem Tool(string action)
        {
            var (label, icon) = QuickActions.Presentation(action);
            return new(label, icon ?? TablerIcon.Circle, disabled: tools?.Allows(action) != true)
            {
                OnInvoke = () => _vm.OnTool?.Invoke(action),
            };
        }

        return menu switch
        {
            "File" =>
            [
                new("Library", TablerIcon.LayoutGrid) { OnInvoke = () => ShowLibrary() },
                new("Add to scene", TablerIcon.Plus) { OnInvoke = () => OnSpawnBrowserRequested?.Invoke(_shellMenuAnchor, SpawnBrowserTab.All) },
                new("Pose", TablerIcon.Walk, disabled: SelectedSkeleton() == null, submenuItems:
                [
                    new("Import", TablerIcon.Download) { OnInvoke = () => WithActor(actor => _poseFileSection.RequestImportMenu(actor)) },
                    new("Import from clipboard", TablerIcon.Copy) { OnInvoke = () => WithActor(actor => _poseFileSection.ImportFromClipboard(actor)) },
                    new("Export", TablerIcon.Upload, submenuItems: _poseFileSection.BuildExportSubmenu(_selection.PrimaryActor)),
                    new("Auto-saves", TablerIcon.DeviceFloppy) { OnInvoke = () => WithActor(actor => _poseFileSection.OpenAutoSaves(actor)) },
                ]),
                new("Scene files", TablerIcon.Movie, submenuItems:
                [
                    new("Load from file…", TablerIcon.Folder) { OnInvoke = () => _scenePane.OpenLoad() },
                    new("Save to file…", TablerIcon.DeviceFloppy) { OnInvoke = () => _scenePane.OpenSave() },
                    new("Save to library…", TablerIcon.Upload) { OnInvoke = () => _scenePane.RequestLibrarySave() },
                ]),
                ContextMenuItem.Separator,
                new("Environment", TablerIcon.Sun) { OnInvoke = _vm.OnEnvironment },
                new("Report an issue", TablerIcon.Bug) { OnInvoke = () => _issueReport.Open() },
                new("Settings", TablerIcon.Settings) { OnInvoke = _vm.OnSettings },
            ],
            "Edit" =>
            [
                new("Undo", TablerIcon.ArrowBackUp, _vm.UndoShortcut, disabled: !_vm.CanUndo) { OnInvoke = _vm.OnUndo },
                new("Redo", TablerIcon.ArrowBackUp, _vm.RedoShortcut, disabled: !_vm.CanRedo) { OnInvoke = _vm.OnRedo },
                Tool("Deselect"),
            ],
            "Actor" => ActionContext.ActorTools.Select(Tool).ToArray(),
            "Camera" => ActionContext.CameraTools.Select(Tool).ToArray(),
            "IK" => ActionContext.IkTools.Select(Tool).ToArray(),
            "Light" => ActionContext.LightTools.Select(Tool).ToArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(menu)),
        };

        void WithActor(Action<ActorId> run)
        {
            if (_selection.PrimaryActor is { } actor) run(actor);
        }
    }
}

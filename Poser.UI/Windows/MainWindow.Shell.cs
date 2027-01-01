using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Poser.Application.Scene;
using Poser.Application.Selection;
using Poser.Domain.Identity;
using Poser.Domain.Presentation;
using Poser.Domain.Scene;
using Poser.Domain.Transforms;
using Poser.Domain.Companions;
using Poser.UI.Controls;
using Poser.UI.Views;
using Poser.UI.Widgets;

namespace Poser.UI;

/// <summary>The burger menu and the shell commands it issues.</summary>
public partial class MainWindow
{
    /// <summary>The titlebar burger menu, anchored under its own button.</summary>
    private void DrawShellMenu()
    {
        BuildShellMenu();
        if (_shellMenuOpenRequested)
        {
            _shellMenuOpenRequested = false;
            FloatingMenu.Open(
                "##shell-burger-menu",
                _shellMenuAnchor,
                _shellMenuItems,
                FloatingMenu.MeasureWidth(_shellMenuItems));
        }
        FloatingMenu.Refresh("##shell-burger-menu", _shellMenuItems);
        int clicked = FloatingMenu.Draw("##shell-burger-menu");
        if (clicked >= 0 && clicked < _shellMenuItems.Length)
            InvokeShellCommand((ShellCommand)clicked);
        int subClicked = FloatingMenu.ConsumeSubmenuClick(
            out int subParent);
        if (subClicked >= 0 && subParent >= 0
            && subParent < _shellMenuItems.Length)
            InvokeShellSubmenu((ShellCommand)subParent, subClicked);
    }

    /// <summary>Updates the shell menu when its visible state changes.</summary>
    private void BuildShellMenu()
    {
        // Pose-file commands need the selected actor's skeleton.
        bool poseTarget = SelectedSkeleton() != null;
        var poseActor = _selection.PrimaryActor;
        if (_shellMenuRowsBuilt && poseTarget == _shellMenuPoseTarget && poseActor == _shellMenuActor)
            return;
        _shellMenuRowsBuilt = true;
        _shellMenuPoseTarget = poseTarget;
        _shellMenuActor = poseActor;
        var items = _shellMenuItems;
        items[(int)ShellCommand.ShowLibrary] =
            new ContextMenuItem("Library", TablerIcon.LayoutGrid);
        items[(int)ShellCommand.OpenSpawn] =
            new ContextMenuItem("Add to scene", TablerIcon.Plus);
        items[(int)ShellCommand.Pose] =
            new ContextMenuItem(
                "Pose", TablerIcon.Walk, disabled: !poseTarget,
                submenuItems:
                [
                    new ContextMenuItem("Import", TablerIcon.Download),
                    new ContextMenuItem("Import from clipboard", TablerIcon.Copy),
                    new ContextMenuItem("Export", TablerIcon.Upload),
                    new ContextMenuItem("Auto-saves", TablerIcon.DeviceFloppy),
                ]);
        items[(int)ShellCommand.Scene] =
            new ContextMenuItem(
                "Scene files", TablerIcon.Movie,
                submenuItems:
                [
                    new ContextMenuItem("Load from file…", TablerIcon.Folder),
                    new ContextMenuItem("Save to file…", TablerIcon.DeviceFloppy),
                    new ContextMenuItem("Save to library…", TablerIcon.Upload),
                ]);
        items[(int)ShellCommand.LayoutSeparator] = ContextMenuItem.Separator;
        items[(int)ShellCommand.Environment] = new("Environment", TablerIcon.Sun);
        items[(int)ShellCommand.SceneTree] = new("Scene", TablerIcon.LayoutSidebarLeft);
        items[(int)ShellCommand.Inspector] = new("Inspector", TablerIcon.LayoutSidebarRight);
        items[(int)ShellCommand.Pose].SubmenuItems![2].SubmenuItems =
            _poseFileSection.BuildExportSubmenu(poseActor);
        items[(int)ShellCommand.SettingsSeparator] = ContextMenuItem.Separator;
        items[(int)ShellCommand.ReportIssue] =
            new ContextMenuItem("Report an issue", TablerIcon.Bug);
        items[(int)ShellCommand.OpenSettings] =
            new ContextMenuItem("Settings", TablerIcon.Settings);
    }

    /// <summary>Runs one row of a burger submenu, routed by its parent.</summary>
    private void InvokeShellSubmenu(ShellCommand parent, int index)
    {
        switch (parent)
        {
            case ShellCommand.Pose:
                if (_selection.PrimaryActor is not { } actorId)
                    return;
                switch (index)
                {
                    case 0:
                        _poseFileSection.RequestImportMenu(actorId);
                        break;
                    case 1:
                        _poseFileSection.ImportFromClipboard(actorId);
                        break;
                    case 3:
                        _poseFileSection.OpenAutoSaves(actorId);
                        break;
                }
                break;
            case ShellCommand.Scene:
                if (index == 0) _scenePane.OpenLoad();
                else if (index == 1) _scenePane.OpenSave();
                else if (index == 2) _scenePane.RequestLibrarySave();
                break;
        }
    }

    /// <summary>Runs a top-level menu command using the current window state.</summary>
    private void InvokeShellCommand(ShellCommand command)
    {
        switch (command)
        {
            case ShellCommand.ShowLibrary:
                ShowLibrary();
                break;
            case ShellCommand.OpenSpawn:
                // The menu anchor is also the spawn browser's anchor.
                OnSpawnBrowserRequested?.Invoke(
                    _shellMenuAnchor, SpawnBrowserTab.All);
                break;
            case ShellCommand.Environment:
                _vm.OnEnvironment?.Invoke();
                break;
            case ShellCommand.SceneTree:
                _vm.OnShowScene?.Invoke();
                break;
            case ShellCommand.Inspector:
                _vm.OnShowInspector?.Invoke();
                break;
            case ShellCommand.ReportIssue:
                _issueReport.Open();
                break;
            case ShellCommand.OpenSettings:
                OnSettingsRequested?.Invoke();
                break;
        }
    }
}

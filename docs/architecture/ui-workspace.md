# UI workspace

Poser draws the interface with Dalamud’s ImGui bindings. Windows pass user actions to `Poser.Application`, which decides what to do. Game access belongs in `Poser.Game`. See [Project boundaries](product-and-boundaries.md).

## Windows and panes

`UIManager` starts each frame and applies the shared colors. `UiWindowSet` owns the windows and their drawing order. The Scene window, the Inspector and the toolbar can move independently. `MainWindow` coordinates their content, menus and dialogs.

The Scene sidebar has one tree. `SidebarComposer` builds the ordered rows. `ShellSidebar` keeps matching branches visible during search and draws the rows in view. The Environment row stays above the scroll area.

The main Inspector and each pop-out use one `PresentationScope` in `Poser/Composition/PropertiesContentFactory.cs`. It keeps its target, open tab, scroll position and drafts when the main selection changes. All Inspectors send edits to the same commands and [undo history](application-state.md#undo-and-redo). Pop-outs close when GPose ends.

## Where to change shared behavior

| What you want to change | Where it belongs |
|---|---|
| Title height, padding and close button size | Edit the floating window values in `Rendering/Theme.cs`. `Floating.BarHeight` sets the title height in logical pixels. |
| Title font and color | Change `SurfaceTitleStyle` in `Widgets/TextWidgets.cs`. Both measurement and drawing use this style. |
| Glass, borders and resize colors | Use `Widgets/FloatingSurface.cs`. `UIManager` applies the colors once per frame. |
| Title actions, separator and drag area | Use `Widgets/WindowFrameWidgets.cs`. `WindowMovement` handles dragging and double-clicking outside the controls. |
| Collapse and restore | Use `PanelSize` in `Compositions/WindowFrame.cs`. The window supplies its own size limits. |
| Scrolling and reserved space | Use `ScrollRegion` in `Widgets/ScrollRegionWidgets.cs`. Give the region the full viewport and use its content width for rows. The gutter stays reserved when the thumb disappears. |
| Controls and form rows | Use the shared button, text input, dropdown, switch, slider and tab widgets in `Widgets`. `PageForm` places them in rows. |

## Adding a window

Use `FloatingSurface.PushPanelStyle` and `PopPanelStyle` around the window. Use `WindowFrame` for standard windows and supply the title, close action and any other actions through `WindowFrameProps`. The returned rectangles tell the view where to draw its content. A custom body can use `WindowHeader` directly.

The spawn browser uses the title area for search. Reference images show a fading header above the picture. The toolbar uses the shared title styling and drag behavior, with a grip beside the Poser label so the other tools can use the rest of the row. Dialogs remain movable and leave the other windows usable.

Keep labels on one line. Use the existing action layout to wrap groups of buttons at narrow widths. Report failed actions with `UserNotices.Report` under the name of the control. Check the smallest supported window size, scrolling, dragging, collapse and focus in the game as described in [Testing](../process/testing.md).

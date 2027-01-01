# Basics

## Use the toolbar

The second row groups camera, actor, IK, light and scene tools. Hover over a square for its name and purpose. Blue marks a setting that is on. The buttons stay in place as you change the selection.

Select one light to switch it on or off, change dynamic shadows or toggle reflections. Select a chain end to enable IK. **Bake IK** keeps the solved pose for the selected endpoints. Select the actor to bake all its live chains.

## Find an action

Press **E** and type an action name or shortcut. Use the arrow keys to select a result and press Enter to run it.

Hold **Q** and move toward an action. The button and the ring in the center show which action will run when you release Q. Release in the center or press Escape to cancel. In **Settings → Keybinds**, you can change both shortcuts and choose the action in each direction under **Radial menu**.

Search shows the actions available for your selection and live camera. The radial menu keeps unavailable actions in their assigned positions and dims them. You can still open a submenu when its parent action is unavailable.

Select one actor or its bones to use **Generate physics** or **Center camera on actor**. **Generate physics** creates a group of body colliders. **Toggle scene physics** pauses or resumes hair and clothing movement across the scene. **Toggle portrait** rotates the live camera.

Choose **Add submenu** beside an assigned direction to put more actions under it. The original action becomes the name of the submenu. Assign it to one of the directions inside if you want to keep it available there. Choose **Back** to return to the parent menu and **Save** to keep your changes.

Release Q over a direction marked with an arrow to open its submenu. Click an action to run it or another arrow to go deeper. Click the center to go back one level. Escape closes the entire menu.

## The Poser window

- **Sidebar**: everything in your scene. Click something to select it, Ctrl-click to add or remove it, and Shift-click to select a range.
- The [Inspector](getting-started.md#the-inspector) shows the controls for your selection. For actors and bones, it has **Bones**, **Face**, **Gear**, **Animation** and **Actor** tabs.
- Choose **Environment** at the top of the sidebar to edit weather and lighting. This row stays in place and cannot be deleted. The Environment window stays open as you select other items.
- In the toolbar menu, choose **Scene files** for **Load from file…**, **Save to file…** and **Save to library…**.
- **Library** at the bottom of the sidebar opens your saved poses, scenes, MCDFs and objects.

To add something to the scene, click **+** in the sidebar. Use **Physics** beside the Scene title to pause or resume physics for the whole scene.

## Undo

Press Ctrl+Z to undo and Ctrl+Y or Ctrl+Shift+Z to redo. To undo only changes to what you have selected, press Alt+Z, and Alt+Y to redo them. Removing something is one step, so undo brings it back.

In **Settings**, you can preview the theme and skeleton appearance before saving. **Cancel** discards your edits. A confirmed reset takes effect immediately. Undo limits and automatic backup settings take effect after a successful save.

If Poser cannot read your settings, it disables automatic scene backups so the default limit cannot remove existing backups. Check the warning in Settings before turning backups back on. Poser leaves settings written by a newer version untouched.

Poser keeps 500 steps. To change that, go to Settings › General › **Undo steps**. To change the keys, go to Settings › Keybinds.

## Number fields

- **Drag** sideways to change the value. Hold Ctrl for small steps or Shift for big ones.
- **Double-click** to type a value.
- **Alt-click** to reset it.

## Handles and locks

A handle is the marker and gizmo you see in the game view. To hide one, click the handle button on its row in the sidebar. The thing itself stays visible. To start with every handle hidden, turn on Settings › UI › **Hide handles by default**.

Lock cameras, colliders and groups so they don't get moved by accident. A lock stops moving, rotating and scaling. Everything else can still be changed, such as a camera's name or field of view, and a locked thing can still be removed. A locked group only moves as a whole.

## Parenting

To make an actor, object, light, or collider follow something else, pick what it follows in its **Parenting** section. It can follow another thing in the scene or a bone of an actor. **Detach** stops it following and leaves it where it is.

## Game targeting

Clicking in GPose doesn't change the game's target. To change that, turn off Settings › General › **Block game mouse targeting**.

## Reporting a bug

In Poser's menu, choose **Report an issue**. The zip contains version numbers, selected settings, gaze state and up to 500 recent events. It records action types, numeric changes and error types. Actors appear as Actor 1, Actor 2 and so on. The report excludes log messages, file paths and custom labels.

Turn on **Include scene summary** to add item counts and the state of actors, lights, cameras and the environment. The summary cannot restore a scene. **Save report** opens the folder containing the zip. Nothing is sent automatically.

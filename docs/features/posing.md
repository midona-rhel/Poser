# Posing

Posing in Poser means selecting an actor or one of its bones and changing it with the gizmo in the game view. [Getting started](getting-started.md) explains how to select a bone, either from the sidebar or from the Inspector. This page goes into the gizmo, the Inspector pages, and the tools for mirroring, resetting and copying a pose.

In the Inspector, select one bone and click **Select parent** to move up one level in the skeleton. **Select children** adds all visible descendants of the selected bones to the selection.

## The gizmo

When you select something, the gizmo appears on it in the game view. Which handles it shows depends on the tool you've picked on the toolbar:

- With **rotate**, which Poser starts on, the gizmo is a set of coloured rings. Drag a ring to turn the selection around that axis.
- With **move**, it has arrows. Drag an arrow to slide the selection along it.
- With **scale**, it has handles that make the selection bigger or smaller along one axis.
- The fourth tool shows all of them at once, so you can move, rotate and scale without switching tools.

For an actor or bone, the Inspector also shows coloured squares below the rotation ball. Drag a square to move along two axes at once, even when the selection is outside the camera view. Red moves along Y and Z, green along X and Z, and blue along X and Y. The squares follow the scene gizmo's orientation. A square disappears when you see its plane edge-on.

Press Escape while you're dragging to cancel the drag. Every drag is one step in the undo history, so Ctrl+Z takes back exactly one drag.

The rest of the toolbar changes how the gizmo behaves. **Local** lines the gizmo up with the selected bone, so its rings follow the way the bone is already turned, while **World** lines it up with the game world. **Self** turns a bone around its own joint and **Parent** turns it around the joint above it, which is useful for swinging a whole forearm from the elbow. **Link** and **Mirror** make the matching bone on the other side of the body copy your edits, either as they are or mirrored.

**Cycle symmetry** changes the same setting as the toolbar. With per-bone symmetry on, it changes the selected bones. Click their active mode on the toolbar to clear the override. With no bones selected, the shortcut changes the global mode.

Ctrl-click a bone category in the sidebar or matrix to toggle its bones. If both sides of a linked pair are in the category, the pair changes once. Shift-click selects the displayed range.

At the bottom of the Bones tab, the **Parenting** checkboxes decide whether the bones below the selected bone follow it. With **Pos** and **Rot** on, rotating a shoulder carries the whole arm along. Turn them off to change one bone without moving the ones attached to it.

You can change the size of the gizmo under **Gizmo size** in Settings › Gizmo.

## Selecting several bones

Ctrl-click bones, in the sidebar, in the game view or on the bone maps, to select more than one. The gizmo then changes all of them together. On the **Body**, **Face** and **Gear** maps you can also drag a box around several bones to select them at once.

When bones sit on top of each other in the game view, scroll the mouse wheel over them to choose between them. **Wheel over stacked bones** in Settings › Skeleton decides how that works. With **Ktisis**, the wheel moves a highlight from bone to bone and a click picks the highlighted one. With **Brio**, the wheel selects each bone as it reaches it.

## The Bones tab

In the Inspector, open **Bones** and select **Map**. **Body** shows the whole body with hands, feet and tail when available. **Face** shows the facial bones. **Gear** shows the bones for hair and clothing. Select a circle to edit that bone.

Type a name in **Find a bone** to dim the other circles. Below the search box, choose a map from the list, open **Edit** to customize it or turn on **Mirror** to swap left and right. Copy a built-in map before editing it. If Poser cannot save your changes, the editor stays open so you can retry. If another window changed the same preset, reopen it to see the saved version.

To save the set of bones visible in the game view, right-click the actor and choose **Bone presets** then **Manage presets**. The presets are shared across actors. Poser keeps your custom list even if it has the same name as a built-in preset.

Actors that aren't humanoid, such as many minions and mounts, have a single **Bones** page in place of the three maps.

**Matrix** lists the bones in groups, such as **Head**, **Eye** and **Mouth**, with a small button for each one. Where a bone comes in pairs or chains, the buttons are labelled **L** and **R**, or numbered along the chain.

**3D** shows the actor's skeleton in a separate 3D view inside the window, away from everything else in the game. You can turn, zoom and pan that view, and **Reset view** restores the original angle, zoom and position. In the Inspector, the button is below the view on the right.

Open **Bones** > **IK & Parenting** to edit [IK](ik.md) for a bone or the whole actor. Open **Face** for [Expressions and gaze](expressions-and-gaze.md).

## Mirroring and resetting a pose

The **Pose** section below the bone map contains the controls for the whole pose.

**Mirror edits** swaps all your edits between the left and right side of the actor, so a pose with the right hand raised becomes the same pose with the left hand raised. Bones in the middle of the body, like the spine, are mirrored onto themselves. **Flip bone** only mirrors the selected bone's own edit, and does nothing on a bone you haven't changed.

The **Reset** buttons clear your edits. **Bone** resets the selected bones, while **Body**, **Face** and **Hair** reset that whole part of the actor. **All** resets everything Poser changed on the actor: the pose, expression, gaze, IK, animation and appearance. The actor stays where it is in the world, and your stashed pose is kept. Resetting is one undo step, so Ctrl+Z brings everything back.

## Copying a pose to another actor

**Stash**, in the same section, keeps a copy of the actor's pose as it looks right now. Select another actor and press **Apply stash** to give it the same pose. Hovering **Apply stash** shows which actor the pose came from and when.

There's only one stash, and stashing again replaces it. **To stash** in the pose export menu and **From stash** in the import menu use the same stash, and it's cleared when Poser closes. To keep a pose for longer, save it to a file or the Library, as described in [Poses and the Library](poses-and-library.md).

To copy a whole actor in its current pose, right-click it in the sidebar and choose **Duplicate › Duplicate with pose**. The copy appears in the same spot, frozen in the same pose, face and IK included.

## Moving several things together

When you select two or more things in the sidebar, the Inspector shows the selection, and the gizmo moves, rotates and scales all of them around their shared centre. Press **Group…** in the Inspector to keep them together as a group, which then shows up in the sidebar like any other thing. **Scaling a group** in Settings › Gizmo decides whether scaling a group makes its members bigger or only spreads them further apart.

**Move to camera**, in the Inspector and in each thing's right-click menu, puts the selection 2.5 yalms in front of the camera. A light goes 1 yalm in front and points where the camera is looking.

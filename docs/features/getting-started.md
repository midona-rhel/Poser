# Getting started

Poser is a plugin for posing actors and other things in a Final Fantasy XIV scene. It works while you're in GPose.

When you enter GPose, Poser opens Scene, Inspector and the toolbar in separate windows.

## The sidebar

The Scene window is your sidebar. It lists everything that's currently in your Poser scene, which at first is the main camera and your character.

When you select your character in the sidebar, the Inspector shows its controls. A gizmo also appears on your character in the game view, so you can move or rotate the whole actor right away.

To pose a single bone, you first select it. There are two ways to do that.

**From the sidebar.** Click the arrow to the left of your character's name. The actor opens up to show its **Skeleton**, which is split into groups such as **Head**, **Body**, **Tail** and **Clothing**. Open a group to find a bone in it. The eye icon at the end of each row shows or hides those bones in the game view, so clicking the eye next to **Skeleton** draws every bone on your character, and you can click a bone there instead.

![The sidebar with Actor 1 opened up to show its Skeleton and the bone groups under it, each with an eye icon at the end of its row](../images/sidebar-skeleton.png)

**From the Inspector.** Choose **Bones** then **Map** to pick bones on the body, face or gear. **Matrix** lists bones in a grid. **3D** shows a skeleton you can turn around.

Whichever way you select a bone, the gizmo in the game view moves to it, and from then on it only changes that bone.

The **+** beside **Scene** adds actors, props, lights and cameras. Hover over **Scene** to see actor and bone counts, the frame rate and the build branch when available. **World markers** lets you mark actors, lights, objects and effects in the game view. The number shows how many categories are on. **Library** at the bottom of the sidebar opens your saved poses, scenes, MCDFs and objects. **Settings** sits beside **Library**.

## Scene controls

Use **Physics** beside the Scene title to pause or resume physics for the whole scene. This affects movement such as swaying hair and clothes.

Select **Environment** above the scene tree to open Lighting, Sky, Atmosphere and World. In the toolbar menu, choose **Scene files** for **Load from file…**, **Save to file…** and **Save to library…**.

At the bottom of the bone map is a bar with the **Parenting** checkboxes. They decide whether the bones attached below a bone follow it when you change it. With **Pos** and **Rot** on, rotating a shoulder carries the arm and the hand along with it. Turn them off when you want to move one bone without touching the bones below it. **Clear selection**, on the same bar, deselects everything.

## The Inspector

The **Inspector** follows your selection. Use **Pop out** beside the close button to open another Inspector for the selection on the same page. In Settings, **Window opacity** sets the opacity of windows, buttons and input fields from 25% to 100%. When you pop out an actor's properties, its Inspector follows bone selections on that actor and stays with that actor when you select another one.

- **Bones** shows the bone maps. Choose **Body**, **Face** or **Gear** to select a bone. Use **Mirror** to swap left and right. Choose **Matrix** for a list of bones or **3D** for a skeleton you can turn. The **Parenting** checkboxes below these views control which changes carry over to child bones. **Select children** adds the bones below it to your selection.
- **Bones** > **IK & Parenting** shows the selected bone's chain, controls for all chains on the actor and the target you can attach the selection to.
- **Face** contains **Expression** and **Gaze**.
- **Gear** opens the equipment controls. To pose clothing instead, choose **Bones** and then **Gear**.
- **Animation** shows the actor's animation controls. Use **Animation** to pause or resume the selected actor.
- **Actor** opens **General**, **Appearance** and **Equipment**. Open **General** to import or export a pose.

The rotation ball and transform fields stay at the top of every Inspector tab when you select an actor or a bone. Drag the rings to rotate the selection or edit the fields beside the ball. The rows show position, rotation and scale. Drag a value sideways to change it or double-click to type a number.

**Copy** and **Paste** transfer all three rows between individual bones or between actors. Poser keeps separate copies for actors and bones. Bone positions are relative to the model. **Reset bone** clears edits on the selected bones. **Reset transform** restores the actor's position, rotation and scale.

## The toolbar

Open **Windows** to show or hide **Scene**, **Inspector** and **Environment**. A check mark means the panel is visible.

Drag the grip beside **Poser** to move the toolbar. Double-click the name to collapse or expand it. On a narrow screen, groups of buttons wrap onto another row.

- **Undo** and **Redo** use the same history as Ctrl+Z and Ctrl+Y.
- **+** opens the same menu as **+** in the sidebar.
- The menu button opens the file and layout commands, issue reports and settings.
- **Move**, **Rotate**, **Scale** and **Omni** select the gizmo tool. **Omni** shows all three tools together.
- **Local** and **World** line up the gizmo with the selection or the game world.
- **Self** and **Parent** rotate a bone around its own joint or the joint above it.
- **Off**, **Link** and **Mirror** control how the matching bone on the other side of the body follows an edit.
- **Environment** opens the environment controls, even when the properties panel is hidden.
- **Actions** searches by action name or shortcut.
- **Windows** also lists open pop-outs and other windows. Choose one to bring it to the front.

## Where to go next

- [Posing](posing.md) covers the gizmo, the Pose tab and groups in detail.
- [Animation](animation.md) covers playing and layering animations.
- [Scenes](scenes.md) covers saving and loading your work.
- [Basics](basics.md) covers undo, number fields and other things that work the same everywhere.

Right-click an item in **Scene** to see its commands. When several common actions are available, their icons and labels appear across the top. Choose **Duplicate** to copy an item directly. When available, **Duplicate with pose** appears below the icons. An arrow on the right opens more choices.

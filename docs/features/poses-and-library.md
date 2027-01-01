# Poses and the Library

Poser saves poses as `.pose` files, in the same format as Brio, so poses work in both. It can also read the older `.cmp` files from CMTool, which only hold rotations, so they never move a bone or the actor.

## Loading a pose

The **Import** row is on the **General** page of the **Actor** tab. The same commands are in the actor's right-click menu under **Pose**, and in the menu on the toolbar.

Click the three dots on the **Import** row to choose a source. The menu includes **From file**, **From library**, **From clipboard** for a pose copied in Poser or Brio, **Reapply last** for the last pose the Inspector successfully imported, and **From stash**. **A-pose**, **T-pose** and **Reference** put the actor straight into one of those poses. Reapply uses the current options. It does not reuse a selection of bones from the file dialog. Library poses respect the reset option. Auto-saves reset the pose before restoring it. Use **From file**, **From clipboard** or **Library** on the row to go directly to that source.

The same menu has the options that decide how much of the pose is used:

- **Type** loads the **Body**, the **Expression**, or both.
- **Position**, **Rotation** and **Scale** choose which parts of each bone to take from the file. **Model**, off unless you turn it on, also moves the actor to where the pose file had it.
- **Selected bones** only loads the pose onto the bones you've selected, and **Include descendants** adds the bones below them. **Anchor positions** keeps those bones in place and only takes their rotation and scale.
- **Reset first** clears your edits on every bone before loading, including bones the file doesn't have.
- **Exclude ear bones** leaves the ears as they are, and **Freeze** keeps the actor paused afterwards.
- **Smart** loads a file that only has a face as an expression.

Loading a pose is one step in the undo history.

## The file browser

Clicking a pose in the file browser previews it on the actor, using the options you chose, and **Load** or a double-click loads it. Turning or moving the preview only moves the preview. With **Single-click mode** on, one click loads the pose and closes the browser.

## Saving a pose

On the **Export** row, **To file** saves the pose to disk. When you export to the Library, the suggested file name is the nickname you set in Poser or **Pose**. Click the three dots to see all destinations, including the Library, clipboard and stash. The stash is the same one as **Stash** in the Pose section, described in [Posing](posing.md).

A saved pose has the bones exactly as you see them, including what IK did to them. The IK settings themselves aren't saved.

## The Library

**Library**, at the bottom of the sidebar, opens your saved poses, scenes, MCDFs and objects in a window of their own. It has five tabs: **Poses**, **Auto-saves**, **Objects**, **MCDF** and **Scenes**. On the **Objects** tab, the switches along the top choose which kinds to show, such as actors, lights, cameras, furniture, props and environments.

The underline marks the open tab. The selected folder and files use your accent colour. Use the slider beside the search field to resize thumbnails.

On the **Poses** and **MCDF** tabs, **Apply** uses the actor chosen in **Apply to**. **Spawn as new** adds an actor and applies the selected file to it. You can also right-click the file and choose **Spawn as new actor**. Poser waits for the new actor's skeleton before applying an MCDF.

Search matches file names immediately. The first pose search or tag filter after opening the Library also reads authors and tags in the background, including those of poses you have not viewed. The Library lists auto-saves in the background when it opens. **Auto-saves** starts with the newest files first. Use the sort dropdown on any tab to choose **A to Z**, **Z to A**, **Newest** or **Oldest**. Files in folders or scene sections stay together. Select a file to see its details. If you copy files into the folders from outside Poser, press the button next to the search to look through the folders again. A file Poser can't read stays in the list, with a note saying why. **Open in Explorer** opens Poser's folder.

## Where files are kept

Ctrl-click adds or removes a file from the selection. Shift-click selects a range in the order shown. A search or a collapsed section can hide files. Hidden files are left out of Move and Delete. If a selected file changes while the Delete dialog is open, select the files again to confirm the new selection.

Opening or refreshing the Library leaves old backups in place. The normal retention setting still applies to scene snapshots. **Edit metadata** reads the pose when the dialog opens. If another program changes the file, reopen the dialog before saving.

With **Also add to library** enabled, Poser copies a character file only after the import succeeds. If the file changes before it can be copied, the import stays in place and Poser reports the failed copy.

Poser keeps its files in `Documents/Poser`, in the folders `Poses`, `Scenes`, `MCDFs` and `Objects`. Scene snapshots are kept in Poser's plugin settings folder instead.

To change this, go to Settings › Library. **Poser folder** moves the folder Poser keeps its own files in. Brio's and Anamnesis's pose folders in `Documents` are listed as well, and Poser reads them without ever changing them. **New source** adds another folder for the Library to read. You can rename, move, switch off or remove your own folders, and removing one never deletes its files. Changes only apply once you press **Save**.

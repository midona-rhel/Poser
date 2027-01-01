# Scenes

A scene is everything you've set up in GPose: the actors and their poses, objects, lights, cameras, the environment, overlays and groups. Poser saves it as one `.xivs` file that you can load again later, or share with someone else. Open the toolbar menu and choose **Scene files** to save or load a scene.

## Saving a scene

Choose **Save to file…** and enter a file name. You can add a **Description** below the file list. To save in the Library instead, choose **Save to library…**. If the file exists, press **Replace** to confirm. If another file takes a new name while Poser captures the scene, the save stops and leaves that file alone.

Two options decide what goes into it:

- **Include animation**, on by default, saves what each actor is playing, so the scene comes back moving. With it off, the scene only keeps how everything looks at the moment you save.
- **Include appearance files**, off by default, saves each actor's appearance and the mods it needs into the file, so the scene looks the same on another computer. Including mods can make the file much larger.

In **Save Scene**, the two switches sit side by side below the file list. The same options appear when you save a scene to the Library.

A scene always keeps each actor's pose, position, visibility, gaze, companion and model, and the name of the Penumbra collection you chose for it. It doesn't keep the mods themselves, unless you include appearance files. With **Anonymous mode** on, actors are saved as "Actor 1", "Actor 2" and so on.

## Scenes and MCDFs

An MCDF is a finished appearance that's never edited, while a scene is something you keep coming back to and changing. So when you load a scene you saved with **Include appearance files**:

- An actor that had an MCDF applied when you saved gets that MCDF again, and its appearance stays locked.
- Every other actor gets its appearance back and stays editable, with the mods of its collection. **Reset** on the Actor tab gives back the look it had before you loaded the scene.
- A scene someone else saved on their computer loads every actor's appearance as an MCDF, locked, because their mods aren't on your computer.

Actors a scene adds start out as copies of your own character. An actor that was saved without its appearance comes back looking like your character, and Poser tells you when you save and when you load.

## Loading a scene

Choose **Scene files** → **Load from file…** in the toolbar menu, or open the scene from the Library. Clicking a scene in the Library first shows what's in it: where and when it was saved, the weather and time of day, how many actors, MCDFs, objects, lights, cameras, overlays and groups it has, whether its animation is saved, whether it was saved on this computer, and how big it is.

Choose what to restore below the file list.

- **Clear the session first** removes everything from your current scene after Poser checks the file. You cannot undo the removal. With it off, the loaded scene is added to what you already have.
- **Placement** decides where the scene ends up. **As saved** puts it exactly where it was saved. **Relative to camera** and **Relative to selected actor** keep the same distance and direction from the camera or the selected actor as when it was saved. **In front of camera** puts it 3 yalms in front of the camera. If you choose a camera or actor that is unavailable, loading stops before the scene changes.
- **Include** picks which parts of the scene to load: **Actors**, **Objects**, **Lights**, **Cameras**, **Environment**, **Overlays** and **World objects**.

A scene saved in the area you're in starts on **As saved**, and anywhere else it starts on the **Placement** chosen in Settings › General. Characters from the scene that are already in GPose, like your own character, are used as they are instead of being added a second time.

Loading a full scene returns borrowed scenery to the matching map object in the original area. Spawning an object or group from the Library creates a separate copy, even when the entry was saved from borrowed scenery. If the game cannot spawn that model, Poser reports the failure and leaves the map object alone.

Poser reports the result when the operation finishes.

If none of the selected items pass the file checks, Poser leaves the current scene in place. A saved environment can load by itself.

Loading a scene is one step in the undo history. Ctrl+Z removes what the load added and puts back what it replaced, such as the camera that was live, and Ctrl+Y loads the file again. Undo can't bring back what **Clear the session first** removed.

## When part of a scene doesn't load

If only part of the scene loads, you can undo the restored items together.

The load doesn't start, and nothing changes, when:

- the file is damaged, too large, or from a newer Poser;
- the scene is placed relative to where you stand, but the file doesn't record where you stood when it was saved, as in some older files.

The load stops and takes back what it had done when:

- an actor can't be added at all;
- you leave GPose before the load finishes;
- something unexpected goes wrong, for example while setting the environment.

Taking it back removes what the load added, puts back the environment and the cameras, and gives the actors it reused their earlier pose and position. It can't bring back what **Clear the session first** removed.

The following problems allow the rest of the scene to load.

- one entry in the file is broken, for example an object with an impossible position. That entry is left out. For the rest of the load a broken actor counts as not loaded, as below.
- an actor's body hasn't appeared after 10 seconds. The actor stays, but nothing more is done to it: it gets no pose, animation, name, gaze or companion, and its appearance may not be finished. For the rest of the load it counts as not loaded, as below.
- an object, overlay, world object, light or camera can't be added, or an actor's appearance, companion, animation, pose, name or gaze doesn't go back on. The same goes for frozen water and physics, the camera that was live, saved groups and parent links, and group members that weren't there in time.
- a light is attached to an actor that wasn't loaded. That light isn't added, rather than being left floating in the world.
- a camera follows an actor that wasn't loaded. The camera is added without anyone to follow.
- an actor looks at an actor that wasn't loaded. Its gaze isn't put back.
- housing furniture hasn't finished loading its model after 10 seconds. It stays and appears once the game loads it.

Some things load with a note instead of a failure: a Penumbra collection the scene names that doesn't exist on this computer (the actor keeps its own collection), an appearance file that has changed since the scene was saved (it is applied as it is now), and a light whose gobo the game no longer has (the light loads without it).

## Animation in scenes

With **Include animation** on, the scene saves every animation layer each actor was playing, with its loop, speed, weight and the frame it had reached, as well as held expressions, stances, the weapon and **Lock position**. When you load it, every actor carries on from where it was, paused actors stay paused, and your posed bones go back on top of the animation.

Animations are looked up in the game and mods of whoever loads the scene, so the same scene can play something different on another computer. Turn **Include animation** off if the scene should look exactly the same everywhere.

## Automatic snapshots

While you're in GPose, Poser saves your whole scene by itself every so often. You can change this under **Auto-save scenes** in Settings › General: **Every** sets how many seconds apart the saves are, and **Backups kept** how many are kept. An empty scene, or one that hasn't changed, isn't saved again. A snapshot that falls due while a scene is being saved or loaded, or while a pose is being imported, is skipped, so it never catches a scene or pose halfway through a change; the next one comes one interval later. Snapshots keep the sidebar groups and parent links, like a scene you save yourself. Leaving GPose does not take another snapshot. **Delete backups on exit** removes existing backups and discards queued writes when you leave normally. After a crash, completed backups remain available.

Open **Library** → **Auto-saves** and select a scene backup. Choose the placement and press **Load scene**. This replaces the current scene and restores every category. Undo cannot recover the scene it replaced.

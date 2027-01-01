# Animation

Select an actor and open **Animation** in the Inspector to play an emote or another animation. Bones you pose stay posed during playback. For example, you can play a dance and still adjust where the hands are.

Use **Physics** beside the Scene title to pause hair and clothing movement for the whole scene. Poser saves the last successful setting with the scene. If a change fails partway through, Poser tries to restore the previous setting and tells you if recovery is incomplete.

## Playing an animation

The **General** section at the top of the Animation tab is the simple way to play something. Press **Choose animation** to open a list of everything the actor can play. The buttons at the top of the list narrow it down: **Compatible** shows what fits this actor, **Emotes** and **Actions** show only those, and **Raw** shows the game's animation files directly. **All**, **Sheathed** and **Drawn** filter by whether the weapon is out.

Pick an animation and press **Apply** to play it. **Reset** restores the previous animation. If Apply switches layers, one **Undo** restores both layers and the active layer for **Scrub** and **Reset**.

Below that, in the same section:

- **Loop** starts the animation again every time it ends.
- **Play emote start** plays an emote from its very beginning, including how the actor gets into it. With it off, the emote goes straight to the part that repeats.
- **Stance** puts the actor in its idle, chair, ground or sleep stance. The arrows next to it step through the variations of that stance, the same ones `/cpose` goes through in the game.
- **Weapon** draws or sheathes the actor's weapon.
- **Lock position** keeps the actor where you put it, even if the animation would normally move it. If you move the actor while it is locked, unlocking keeps your new placement.

Some emotes look different depending on whether the actor is standing, sitting or mounted. Poser plays the version that matches how the actor is right now, like the game does, and tells you if the emote has no version for that. A sitting actor stays seated while it plays the seated version.

## Playing several animations at once

Turn on **Advanced animation** to play more than one animation on the same actor. The tab then shows a section for each layer, and every layer plays its own animation:

- **Full body** moves the whole actor.
- **Upper body** moves the arms and torso on top of the full body, for example to wave while walking.
- **Facial** moves the face.
- **Additive** adds a small motion on top of everything else, such as a nod.
- **Lips** moves the mouth as if the actor were talking.

Each layer has its own **Choose animation**, **Apply** and **Reset**. **Reset** clears the layer’s weight change and turns off **Loop** even if you have not chosen an animation. Lips has no Loop switch. **Speed** goes from 0 to 2, where 0 stops the layer on its current frame and 1 is normal speed. **Weight** goes from 0 to 1 and decides how strongly the layer shows, so you can blend an animation in partly.

After pausing the whole actor, press **Play** on one layer to resume just that layer. The other layers keep their previous speeds for when you resume them. Scenes saved with animation include the position, speed and weight of the Lips layer.

While Advanced animation is on, the animation controls in General are greyed out, and the other way round. Turning Advanced animation off resets every layer.

## Scrubbing through an animation

With **Advanced animation** off, **General** shows **Speed** for the whole actor and **Scrub** for the active layer.

Every layer has a **Scrub** bar. Drag it to move through the animation by hand, frame by frame. The layer pauses where you let go, and the play button next to the bar carries on from there. Props the animation brings along, like a cup in a drinking emote, and its effects follow along as you scrub. You can still scrub an animation that has already finished playing. If you scrub back after the game removes a prop, it can take a few frames to reappear.

Dragging **Scrub** pauses the layer and moves it in one edit. Undo returns to the point where you started dragging and resumes playback if the layer was running. Redo holds the frame you chose. If the animation has ended, Poser starts it again and holds it at the time you chose. If the animation is still loading, Poser waits to apply the scrub. Resetting the layer or playing another animation cancels that request. After a gear change redraws the actor, Poser tries to return all five layers to their saved frames.

When you load a scene with a paused animation or redraw the actor, a prop can take a moment to appear. Once it attaches, Poser updates the effects at the paused frame. For example, in **Blow Bubbles**, the bubbles appear at the wand. Their pattern can change each time the game recreates the effect.

## Mounts, minions and ornaments

A mount, minion or ornament attached to an actor has its own Animation tab when you select it in the sidebar. It's a shorter version, with **Choose animation**, **Apply**, **Reset**, **Speed** and **Scrub**.

## Turning a pose into an idle animation

Poser can save an actor's current pose as a mod that replaces one of the game's standing poses, so anyone who installs the mod stands in that pose.

Right-click the actor in the sidebar and choose **More › Export Idle Pose**. In the window that opens, keep **Static pose** or give the mod another name, pick which `/cpose` stance it replaces, and tick the races and genders to make it for. **Save and Export** then saves a `.pmp` file that Penumbra can install.

The mod has the body pose and the face, including a baked expression. Hair and cloth movement, gear, where the eyes look, and body shape changes from Customize+ aren't part of it. Making the mod for other races than the actor's own is experimental: bones are matched by name, so proportions and the face will differ, and hands may not touch what they touched in the original.

# Expressions and gaze

In the Inspector, open **Face** to find **Gaze** and **Expression** together. You can collapse either section.

## Expressions

The **Expression** section has the game's facial expressions at the top. Choose one and press **Preview** to hold it on the actor's face. **Reset** takes it off again, and **Bake** turns it into bone edits that you can keep adjusting by hand. If Preview doesn't seem to do anything on a paused actor, press it again.

Below that are sliders for single parts of the face, such as blinking, the brows, the jaw and the lips. **Combine L/R** puts each left and right pair on one row, and **Link L/R** makes both sides of a pair move together. **Unlocked** swaps the sliders for number fields without limits. **Reset** sets every slider back to zero, but keeps your own edits to the face bones.

A held expression isn't the same as the **Facial** layer on the Animation tab, which plays a facial animation that keeps moving. Applying one takes off the other.

## Gaze

Open **Face** > **Gaze** in the Inspector to choose what an actor looks at.

**Mode** sets what the actor looks at:

- **Off** leaves it to the game.
- **Forward** looks straight ahead.
- **Camera** keeps looking at the camera.
- **Point** looks at points you place in the world.
- **Actor** looks at the actor you pick under **At**.

**Eyes**, **Head** and **Body** turn each part on or off. The lock beside a part freezes it where it's looking right now, and pressing the lock again lets it follow the target.

In Point mode, the point appears between the actor and the camera, and you move it with the gizmo. The sidebar lists the enabled points under **Gaze control**. Select one point at a time to move it. You can keep a point selected while adding or removing other objects. Turning off that part or leaving Point mode returns the selection to the actor. The camera button next to a part moves its point to the camera.

In Camera, Point and Actor mode, the eyes, head and body still land on the target after you pose the spine. In Actor mode they look at the other actor's head. Posing the neck or the head turns it on top of where the gaze points. The game still limits how far the eyes and head can turn.

If the actor someone is looking at leaves the scene, the gaze stops and the Gaze section tells you.

The game also turns an actor's head toward its game target, the actor it has targeted, even with gaze off. When an actor has one, the Gaze section shows it under **Game target**, and **Clear** removes it.

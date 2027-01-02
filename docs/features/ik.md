# IK

IK lets you pose a whole limb or chain of bones by dragging its end. Select a bone and open **Bones** > **IK & Parenting** in the Inspector. Under the bone's name, turn on **Live IK**. Dragging the bone then bends the bones above it to follow.

Turning IK on or off never moves anything. When you turn it off, the limb stays where IK put it, and you can keep editing the bones by hand. Your IK settings are kept for the next time you turn it on. **Bake** does the same as turning IK off, and **Reset** puts the bone's IK settings back to their defaults without turning IK off.

On the same page, the **Actor** section contains the controls for the whole actor. **Enable all**, **Disable all** and **Bake all** work on every limb at once and **Show bones** highlights the bones IK moves. **All** in the Pose section turns IK off on every chain.

Turn on **Limb handles** under **Actor**. Circles mark wrists and rounded squares mark ankles. A short line points left or right for the actor’s side. Only complete limbs appear. A missing limb leaves the others available. The switch resets when you leave GPose.

Click a handle to select its bone. Turn on **Live IK** for that limb or use **Enable all**, then drag a handle to move it in the camera plane. Press Escape during a drag to cancel. Release to finish one undo step. To rotate a forearm or shin directly, turn off **Live IK** or use **Bake** first. Hiding the handles leaves IK and Bake available.

When you reach with a hand using **Two Joint**, the clavicle follows the reach, including when you move the hand behind the back. The Shoulder bone shares the turn between the clavicle and the upper arm. With **Keep rotation** on, the wrist bone shares the turn between the forearm and hand. **Bake** keeps the clavicle, shoulder and wrist positions and rotations.

With **Two Joint** and **Live IK** on, select a wrist or ankle to show a diamond beside the elbow or knee. Drag the diamond to adjust **Swivel**. For example, to turn a knee outward, select its ankle and drag the diamond toward the outside of the leg. The foot stays in place. If the leg is straight, bend it slightly to see the direction.

## Plant

Select a hand or foot and click **Plant** in the top toolbar. It is available for **Two Joint** with **Target** set to **Actor** or **World**, or when the limb is already planted on an actor. Click a surface to plant the hand or foot there. On an actor, hold the mouse button and drag to slide along the body or clothing. Release to keep the last reachable contact. To slide again, choose **Plant** and drag from the planted hand or foot. Press Escape or right-click during the drag to restore the previous pose. This turns on **Live IK** in one undo step. If Poser matches the point to an actor’s body or clothing, **Target** shows **Bone**. The named bone has the strongest influence on the point. The other bones that shape the triangle also move the contact. Click the surface again after changing outfits.

If no triangle matches, **Target** shows **World**. The joint stays at the same spot in the scene while it remains within reach. Switch **Target** to **Actor** to release it.

An amber ring means the point is out of reach. The ring disappears over the sky and at unclear edges. Right-click or press Escape to cancel. When planting a hand, Poser turns the palm toward the surface and uses the hand or glove mesh to check clearance. The fingers keep their current curl. Poser tries different finger directions and elbow positions. It checks wrist bend, arm twist and how far the upper arm reaches behind the chest. If no pose fits, choose a nearer point or turn the actor toward the surface. These checks apply when you click and while you drag. Changing **Swivel** or moving the other actor can push the arm beyond those limits. As you slide, Poser uses the slope under the palm and favours the previous elbow and finger directions while the arm can reach comfortably. If the surface changes shape enough to clip the fingers, use **Plant** again.

On scenery, the palm rests against the plane shown by the ring. The ankle stays above the surface by its height in the reference pose. Shoes can require a manual adjustment.

## Solvers

- **Two Joint** is for arms and legs, and is only offered on a hand or foot. Hands and feet start on it.
- **CCD** bends a chain of bones towards the target.
- **FABRIK** bends a chain both ways from the bone you drag. Every other bone starts on it.
- **Rope** is for chains that hang, like a tail.

Switching solver keeps the end of the chain where it is. **Swivel** turns the bend around the line from the start of the chain to its end, without moving either end.

## Targets

**Target** sets what the end of the chain follows. **Actor** makes it move with the actor, and **World** keeps it at one spot in the world. **Bone** makes it follow a bone of this actor or another one, and **Scene entity** makes it follow an object, a light or an effect. The end then moves and turns with that bone or thing, as if it were attached to it. **Detach** leaves it where it is.

Changing the target doesn't move the bone. If the actor or scene entity followed by **Two Joint** or **CCD** leaves the scene, **Target** switches to **World**. You can keep dragging the end of the chain from its last position. A temporary redraw keeps the link.

**Keep rotation** makes the end of the chain turn with the target as well. Two Joint doesn't have it.

## Settings

For **Two Joint**:

- **Constraints** keeps the limb within its natural reach. With it off, the hand or foot always reaches the target exactly.
- **End rotation** makes the hand or foot turn with the limb. It's off by default, so the hand or foot keeps its rotation.
- **Shoulder**, **Elbow** and **Hand**, or **Hip**, **Knee** and **Foot**, set how much each joint bends to reach the target.
- **Hinge min** and **Hinge max** limit how far the elbow or knee bends.

For **CCD**, **Depth** sets how many bones above the end can move, up to 20. **Iterations** and **Gain** set how hard it works each frame. It also has **Constraints**.

For **FABRIK** and **Rope**, **Parent depth** sets how many bones towards the body the chain reaches, and **Child depth** how many towards the tip. They start at 3 and 0 and can add up to 50. The bone you drag sits between the two, and the far end of each side stays put. FABRIK also has **Iterations**.

## Colliders

FABRIK and Rope chains can bend around colliders. Turn on **Colliders** in the chain's settings and set how thick the chain is with **Bone width**.

You add colliders from the **Overlays** tab of the spawn browser. There are planes, boxes, cylinders, cones, capsules and spheres. A collider only counts while its **Collision** switch is on, even if you hide it.

Select an actor or its bones and choose **Generate physics** in action search or the radial menu. You can also right-click an actor and choose **Create collider**. Either command makes a set of capsules and spheres that fit the actor's body and follow its bones. It fits the body, not the clothes or hair. If you change the actor's body shape later, make them again.

A chain that's held at both ends can still go through a collider if there's no other way.

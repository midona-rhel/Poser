# Appearance

Poser changes how an actor looks through three other plugins: Glamourer for the body, face and gear, Penumbra for mods, and Customize+ for body shape. Everything on this page needs those plugins installed. Tint, opacity and wetness are Poser's own and work without them; they're described in [Actors](actors.md).

All of it is on the **Actor** tab, which has three pages called **General**, **Appearance** and **Equipment**.

## The Appearance page

The **Appearance** page changes the actor's body and face, much like the game's character creator. It has three sections:

- **Body** has the clan and gender, height, bust and muscle controls. Changing the clan or gender redraws the actor.
- **Face** shows four previews in one row. Click a preview to choose from the available options or use the two rows of number controls below them. The third option depends on the clan.
- **Face** has the shapes of the brows, eyes, nose, jaw and mouth, small irises, and the facial features.
- **Colours** has the skin, hair, highlights, lips, eyes, tattoo and face paint colours, picked from the same palettes the game uses. **Highlights**, **Lipstick** and **Reversed paint** switch those on or off.

**Custom colours**, further down, lets you set the skin, hair, highlights, eyes, mouth and facial features to any colour at all, not only the palette ones, and even brighter than the game normally allows. Changing a colour there turns it on, and an outline shows which custom colours are on. Right-click one to turn it off again and get the actor's previous colour back.

Every change on this page is one step in the undo history, including a whole slider drag.

## The Equipment page

Open **Inspector** and choose **Gear**, or open **Actor** and choose **Equipment**. When there is room for two columns, weapons appear side by side, with clothing on the left and accessories on the right. The two swatches beside each slot label show the first and second dyes. A narrow gap separates each applied dye from its accent outline, so even black dye is easy to spot. A neutral outline marks an empty slot. Hover over the item icon to see its full name. **Gear** shows a card for each slot: both weapons, head, body, hands, legs, feet, ears, neck, wrists and both rings. Click an item's icon to choose a different item, and click a dye box to choose a dye. Right-click an icon or a dye box to take it off.

Also on that page:

- **Prop**, on the weapon slots, puts a prop in the actor's hand instead of a weapon.
- **Facewear** holds glasses and other facewear.
- **Show** has the **Hat**, **Visor** and **Weapon** switches, like the game's own.
- **Outfit** dresses every slot at once: **Remove all**, **Smallclothes**, **Emperor's** or **Invisible**.

## Mods, designs and body profiles

The **External appearance** section on the **General** page connects the actor to the other plugins:

- **Collection** puts a Penumbra collection on the actor, so it uses that collection's mods, and redraws it. If Penumbra accepts the change but refuses the redraw, you can still undo the change.
- **Design** applies one of your saved Glamourer designs.
- **Body profile** applies one of your saved Customize+ profiles.
- **Save design** saves the actor's current look as a new Glamourer design, and **Revert** gives the actor back its look from the game.

The reset button next to each of them puts back what the actor had before Poser changed it.

## MCDFs

An MCDF is a file with a character's complete appearance, including the mods it needs. The **Character file (MCDF)** section on the **General** page works with them:

- **Import** applies an MCDF, or an Anamnesis `.chara` file, to the actor. An actor you've posed keeps its pose. If you cancel a replacement or it fails, Poser tries to restore the previous MCDF from its extracted files.
- **Export** saves the actor as an MCDF, with its mods, look and body shape. You can export your own character and actors you spawned or adopted.
- **Reset MCDF** removes everything the MCDF changed on the actor. If cleanup failed, try again after the required plugins are available. Retrying cleanup does not add another undo step.

When you add an actor from a character file, Poser waits up to 30 seconds for the actor to load. While **Waiting for actor** is visible, **Cancel** stops the import and leaves the new actor in the scene. You can start another character file operation when the wait or import ends.

An actor with an MCDF applied can't be edited on the Appearance and Equipment pages. Press **Reset MCDF** first if you want to change it by hand. How scenes save and load appearances is described in [Scenes](scenes.md).

## When the controls are greyed out

If another plugin has locked the actor in Glamourer, or an MCDF is applied to it, an **Appearance access** box at the top of the Actor tab tells you why, and the Glamourer controls are greyed out. Opacity, tint, wetness and the **Glamourer** button still work. Poser never unlocks another plugin's lock, so release it in that plugin.

## Getting the old look back

The first time you change an actor's gear, body or colours, Poser remembers how it looked before. That look comes back when you destroy the actor, press **All** under Reset on the Pose tab, or leave GPose. **Revert**, by contrast, goes back to the look the game gives the actor.

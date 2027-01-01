"""Actor copy and removal: copy the actor with its pose, remove the copy the way the
Remove button does, and undo and redo the removal."""
from bridge import Checks, actors, copy_actor, get, idle, ready, remove, short, wait_until

checks = Checks("actor copy and removal")
ready(checks)

BONE = "j_ude_a_l"  # Left arm in the bone list.


def rotation(actor):
    # Reset can leave the previous posing pass in the raw cache. Read both
    # actors from the live model so repeated edits use the same coordinates.
    return next((bone["rotation"] for bone in get("/bones", actor=actor).get("bones", [])
                 if bone["slot"] == "Character" and bone["partial"] == 0 and bone["name"] == BONE), None)


def saved_edit(actor):
    edit = get("/bone", actor=actor, name=BONE, partial=0).get("authoredModification")
    return edit and edit["rotation"]


def same_as(posed):
    return lambda r: r is not None and abs(sum(r[k] * posed[k] for k in "XYZW")) > 0.9999


paused = get("/pauseall", actor=0)
before = rotation(0)
turned = get("/setbone", actor=0, name=BONE, partial=0, deg=40, axis="z")
changed, posed = wait_until(lambda: rotation(0),
    lambda r: before is not None and r is not None and not same_as(before)(r), timeout=3)
posed_ok = paused.get("ok") and turned.get("ok") and changed and saved_edit(0) is not None
if not checks.step("pose the left arm", posed_ok,
                   f"{short(turned, 120)}, left arm {short(posed)}"):
    checks.finish()

copy_id = copy_actor(checks, with_pose=True)
if copy_id is None:
    checks.finish()
matching, copied = wait_until(lambda: rotation(1), same_as(posed), timeout=10)
checks.step("the copy has the same pose", matching, f"copy's left arm {copied}, actor's {posed}")

before_removal = rotation(1)
saved = saved_edit(1)
removed, saw = remove([f"actor:{copy_id}"])
checks.step("remove the copy", removed and len(actors()) == 1, f"{len(actors())} actors, {saw}")

undo = get("/undo")
ok, listed = wait_until(actors, lambda a: len(a) == 2, timeout=15)
checks.step("undo brings the copy back", undo.get("ok") and ok, f"{len(listed)} actors")
matching, restored = wait_until(lambda: rotation(1),
    lambda r: before_removal is not None and same_as(before_removal)(r), timeout=10)
edit = saved_edit(1)
same_edit = edit is None if saved is None else same_as(saved)(edit)
checks.step("with its pose", matching and same_edit, f"restored left arm {restored}, before removal {before_removal}")

# Bringing the copy back runs as an action, and redo waits for it like any other.
idle()
redo = get("/redo")
ok, listed = wait_until(actors, lambda a: len(a) == 1, timeout=15)
checks.step("redo removes it again", redo.get("ok") and ok, f"{len(listed)} actors, redo {short(redo, 120)}")

checks.finish()

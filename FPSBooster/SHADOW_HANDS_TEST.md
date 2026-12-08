# Shadow Hands — Hysteria visual prototype

## Goal

A practical in-game test of the RealDebuffs Hysteria concept: several dark, elongated hands emerge from the ground around the player and visually reach/grab when the player approaches. This prototype is independent of the Native Models straight-leash experiment.

## Implementation

- Procedural world-space triangle meshes: a smoothly curved forearm that rises from the ground into the wrist, a tapered seven-section palm loft facing the player, four individually tapered fingers, and an opposing thumb.
- Hands are spawned at fixed world positions around the player. They do not orbit or follow the player after spawning.
- Each spawn point attempts a BGCollision ground sample (layer mask 1); if unavailable, it uses the player's current Y plane.
- Proximity is measured from the player's world position to each palm anchor. Within the configured grab distance, the fingers curl, the palm rises slightly, and the forearm tightens. The response eases in/out rather than snapping.
- Mesh triangles are projected with the same view-projection snapshot used by Liquid Lab. When the Liquid Lab scene-depth compositor is active, triangles are submitted to it and receive scene-depth rejection. Otherwise they are drawn as a depthless projected overlay.
- This is visual-only: no character movement, collision, hitbox, status, or native actor modification.

## 0.3.0.123 geometry revision

The first pass placed the palm and fingers in the ground plane, which made the hand read as a flat, oversized block. The revised mesh keeps the spawn anchor on the floor but builds the hand vertically, facing the player. It replaces the wrist/palm overlap with one forearm curve embedded into the palm, uses an ellipsoid palm, moves finger roots into the palm silhouette, and reduces finger width/length to more natural proportions.

## Test procedure

1. Build and load FPSBooster 0.3.0.125.
2. Open `/fpsbooster` and select **Shadow Hands**.
3. Click **Spawn around player** in a broad, reasonably flat outdoor area. The palm should stand upright above the floor, with its face toward the player; the forearm should flow continuously from the floor into the heel of the palm.
4. Walk toward one hand. The nearest-hand distance should decrease and the hand should curl when inside Grab distance.
5. Walk away and confirm it relaxes smoothly. Approach another hand.
6. Enable Liquid Lab's compatible scene-depth capture/compositor and confirm the player and environment occlude the hands correctly.
7. Test uneven ground, stairs, and different camera angles. Use **Clear hands** before spawning another arrangement.

## Expected first-pass limitations

- The mesh is a stylized procedural silhouette, not a fully articulated anatomical hand asset. The palm is a tapered loft; the forearm is a curved tapered tube embedded into the palm; fingers are slim, curved tapered tubes rooted inside the upper palm.
- Fingers curl based on distance to the palm anchor, not actual collision/contact with a foot or leg.
- Spawn anchors are fixed in world space. They do not track the player after spawning.
- The no-depth fallback is a projected overlay; correct occlusion requires the Liquid Lab scene-depth compositor to be active and compatible.
- Ground sampling can fail on some surfaces or territory contexts; the fallback uses the player's current vertical coordinate.
- Geometry and color are deliberately simple for performance and iteration. The hand now uses vertical proportions and a continuous forearm-to-palm silhouette, but it is still a procedural stylized mesh rather than a rigged anatomical asset. This is a visual/interaction proof of concept, not a final RealDebuffs effect.


## 0.3.0.124 anatomy revision

- Forearm is now upright from the ground anchor into the wrist; the Bézier control points no longer run horizontally along the floor. The animated lean toward the player is intentionally small.
- Replaced the ellipsoidal/circular palm with a seven-section loft. The cross-section profile narrows at the heel, broadens through the palm, and tapers slightly at the knuckle line. The heel cap overlaps the wrist tube.
- Reduced hand/finger bulk again: narrower palm, slimmer tapered fingers, and slightly shorter digits.
- Thumb idle pose now projects laterally beside the palm. It no longer sweeps across the palm at rest; only the grab pose draws it inward and toward the player.

### Validation focus

Check the silhouette from front and side views. At rest, the arm should rise almost vertically from the floor, the palm should read as an elongated hand rather than a circular pad, and the thumb should remain visibly beside the palm. During grab, the thumb should move inward without crossing the entire palm.


## 0.3.0.125 — Idle motion and whole-hand grab lean

- Added subtle per-hand idle motion: slow lateral sway, small breathing motion, and staggered low-amplitude finger flex. The **Subtle idle movement** checkbox disables this independently of grabbing.
- Added **Whole-hand grab lean**, adjustable from 10 to 55 degrees (default 30). On approach, the forearm control points, wrist join, palm loft, fingers, and thumb all use one rotated local frame, making the complete hand lean toward the player. The forearm root remains planted.
- Finger curl remains, but is intentionally secondary to the coordinated wrist/hand tilt.

### Validation focus

1. Spawn several hands and remain still. Confirm each hand has gentle, slightly out-of-phase movement rather than a static pose.
2. Approach a hand. Confirm the whole upper arm and hand lean toward the player together while the base remains grounded.
3. Adjust whole-hand grab lean between 10 and 55 degrees; confirm the palm does not flatten or fold unnaturally.
4. Disable idle motion and confirm the hands become still at rest while proximity grabbing remains functional.

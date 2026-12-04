# Mow Poly

![Mow Poly splash](splash.png)

*Your far-off rough is overgrown. With triangles.*

## Description

Makes your course file smaller by thinning out terrain nobody gets close
to. An OPCD outer terrain tile can have close to 70,000 vertices, and it
has them whether it's next to the 1st green or a kilometer behind it. Mow
Poly takes a mesh like that and removes most of its triangles while
keeping the shape of the ground.

- **No Blender needed.** It's a single window inside Unity.
- **No gaps.** Every vertex on a mesh's outer edge stays exactly where it
  is, so neighboring tiles still meet. If the outline would change, the
  mesh is refused.
- **Nothing is moved or repainted.** Vertices are only removed. The ones
  that stay keep their exact position, normal, UVs and paint.
- **You set the limit.** No removed vertex can end up farther from the new
  surface than the distance you choose (15 cm by default).
- **Your originals are safe.** FBX files are never changed. Mow Poly
  saves a thinned copy and points the object at it, and one button puts
  the original back.

**What to expect:** on four real OPCD tiles with the default settings
except **Keep paint borders** turned off, 252,548 vertices became 29,221
and the meshes went from 15.7 MB to 1.5 MB uncompressed, with no flipped
faces. That's about 5 seconds per tile. Heavily painted tiles save less
with **Keep paint borders** on.

Your course file is compressed, so it shrinks by somewhat less than the
uncompressed figure.

## Installation

Made for Unity 2018.2, the version OPCD uses.

**Option A — import the `.unitypackage`** (easiest): download the latest
`.unitypackage` from this repo's
[Releases page](https://github.com/mmoore0011/chickenandribs_mow_poly/releases/latest),
then in Unity: **Assets → Import Package → Custom Package…** and select
the downloaded file.

**Option B — copy into your project**: copy the `Editor` folder's three
`.cs` files into any folder named **Editor** inside your Unity project's
`Assets/` folder.

Open via **Tools → chickenandribs → Mow Poly**. Nothing from this tool
runs in your course; only the thinned meshes are included.

## Step-by-Step Instructions

You should probably only use this tool towards the end of the course build when you're confident any meshes you're planning to mow won't need any more blender modifications.  You may need to replant items in Arborist, but probably net (see item 7 below)

1. **Back up your scene** (File → Save Scene As…, or copy the `.unity`
   file).
2. **Pick the meshes.** Click **Select heavy meshes far from play**. It
   selects meshes at least **Distance from play** away from everything
   named as a tee, green, fairway, fringe or bunker. You can also select
   meshes yourself in the Hierarchy; children of what you select are
   included.
3. **Look over the selection.** Anything seen up close or that a ball can
   land on is better left alone. If you add holes later, meshes that were
   far from play may not be any more.
4. **Choose how short to cut.**
   - **Keep (share)** — `0.1` aims for 10% of the triangles. Try `0.2` for
     meshes that are closer or seen more clearly.
   - **Max change (m)** — the safety limit. When a mesh can't reach your
     Keep target within this limit, it stops early.
   - **Keep paint borders** — keeps vertices where your vertex paint
     changes, so borders don't go soft.
   - **Mow colliders too** — leave this on. If a collider still uses the
     full mesh, the full mesh stays in your build.
5. **Click Trial run.** It shows the results for each mesh and changes
   nothing.
6. **Click Mow selected**, look around the scene, then **save it**. The
   thinned meshes are in `Assets/MowPoly_Meshes`; don't delete them while
   your scene uses them.
7. **Optional: run Lower Terrain Under Meshes again** (GSP menu), with
   the same settings you normally use. Arborist plants trees and rocks on
   the hidden Unity terrain, not on your meshes, and the terrain still
   follows the unmowed shape. Lower Terrain reads the mowed mesh, so
   running it again brings the terrain back in line. **This isn't
   strictly necessary for small adjustments:** with the default Max
   change, trees end up only a few centimetres off the ground, which you
   won't see. It matters more if you raise Max change or mow closer to
   play.
8. **Build your course** and compare the file size. If you re-ran Lower
   Terrain, re-check your Arborist plantings after the build.

**To change your mind:** select the meshes and click **Restore selected**,
or **Restore all in scene**. To try other settings, just mow again; it
always starts from the original, never from an already mowed copy.

## Troubleshooting

- **The course file didn't get smaller** — something still uses the full
  meshes. Check that **Mow colliders too** is on, and read the notes under
  the results: they tell you when other objects in the scene still use
  the full mesh.
- **I changed a tile in Blender and the change doesn't show** — a mowed
  object shows its thinned copy. Click **Find out of date** to select the
  ones whose model file has changed, then mow them again or restore them.
- **Restoring says "Could not restore"** — the original model file was
  deleted or moved outside Unity. Put it back along with its `.meta` file.
- **"turn on Read/Write Enabled"** — select the model in the Project
  window, tick **Read/Write Enabled** on its Model tab, and click Apply.
- **"stopped early"** — not an error. Removing more would break Max
  change, the outline, paint borders or the shape of the mesh. Raise Max
  change or turn off Keep paint borders if you need more.
- **"nothing worth saving"** — less than 10% would be saved, so the mesh
  was left alone.
- **"paint is stored on the object itself"** — the vertex paint isn't in
  the mesh file. Bake it into the mesh first, or skip that mesh.
- **Trees or props float or sink slightly** — the ground under them moved
  by up to about your Max change (slightly more on steep slopes). For
  Arborist trees and rocks, run Lower Terrain Under Meshes again (step 7)
  and re-check them in Arborist. Re-seat other props by hand, or restore that
  mesh.
- **Ctrl+Z after mowing the same mesh twice** — undo switches which mesh
  an object uses, but it can't bring back the previous cut. Mow again with
  the earlier settings.
- **It shares copies between scenes** — two scenes using the same model
  share one mowed copy, so mowing in one also changes the other.

## Feature Requests / Bug Reports

Please open an issue in this repository.

## Version history

- **1.0.1** — Mowing a mesh again (for example after **Find out of date**)
  now shows the new cut straight away. Before, the editor kept drawing
  and colliding with the previous cut until the scene was reopened.
- **1.0.0** — First release.

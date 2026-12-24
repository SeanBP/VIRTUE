namespace VirtueCore.Editor
{
    // The README.txt the platformer's pack writes next to its level
    // (Models/Platformer in the user's data folder; see LockedFilesBuild).
    internal static class PlatformerReadme
    {
        // For the 4.0.0 one-tree layout (Platformer in the data folder).
        public const string TreeText =
@"VIRTUE platformer levels
========================

Any VIRTUE scene file with ""token"" objects is a level: open it with
Select File (gravity comes on by itself) and collect every token without
landing on the ground. Landing, leaving gravity (a fixed view or circling
the camera) or going back to the start puts every token back; Reset
Camera brings gravity back.

The level that came with VIRTUE
-------------------------------
Platformer/Platformer Model.vscene.json     the level (""Detector Climb"")
Platformer/Platformer Events.vscene.json    its fireworks

Change these, or copy one and start your own: any scene file in this data
folder (or a folder inside it) shows up in Select File the next time it
opens. If one of these files is deleted, typing the passphrase that
unlocked them again puts it back (files already here are never
overwritten).

The format
----------
A level is an ordinary VIRTUE scene file (format 4.0.0; the user guide
describes every object type). Every hexahedron and tube is solid while
walking with gravity, so those are the platforms. A level adds:

  {""type"": ""token"", ""position"": [x, y, z]}
      A token to collect, placed like any object (in the header's
      units.length, times its scale). Tokens are counted in file order,
      from 0.

  ""finish_text"" in the header
      Shown when every token has been collected.

When token N of the level that came with VIRTUE is collected, event N of
its fireworks file plays.

The player starts on the ground at (-10, 0, 0), facing the origin, and
walks at the usual speed (4 m/s). A jump rises about 2.5 m and carries
about 4 m forward on level ground, so keep steps under about 2.5 m high
and gaps under about 4 m. These are metres in the world: in a level with
""units"": {""length"": ""m""} and ""scale"": 1.0, as below, they're the file's
own numbers. While a level is played, the walk speed and the explode
slider stay at their defaults, so every level plays the same for
everyone. A short example:

{
 ""header"": {
  ""version"": ""4.0.0"",
  ""title"": ""My Level"",
  ""units"": {""length"": ""m""},
  ""scale"": 1.0,
  ""finish_text"": ""Well done!""
 },
 ""library"": {
  ""collections"": {
   ""step"": {""type"": ""hexahedron"", ""color"": [0.3, 0.6, 1, 0.8],
            ""vertices"": [[1.5,-0.5,-1.5],[-1.5,-0.5,-1.5],[-1.5,0.5,-1.5],[1.5,0.5,-1.5],
                         [1.5,-0.5,1.5],[-1.5,-0.5,1.5],[-1.5,0.5,1.5],[1.5,0.5,1.5]]}
  }
 },
 ""objects"": [
  {""collection"": ""step"", ""name"": ""Step"", ""position"": [0, 0.5, 0]},
  {""collection"": ""step"", ""name"": ""Ledge"", ""position"": [4, 2, 0]},
  {""type"": ""token"", ""position"": [0, 2, 0]},
  {""type"": ""token"", ""position"": [4, 3.5, 0]}
 ]
}
";

        public const string Text =
@"VIRTUE platformer levels
========================

Any VIRTUE model file with ""token"" entries is a level: load it from the
model list (gravity comes on by itself) and collect every token without
landing on the ground. Landing, leaving gravity (a fixed view or circling
the camera) or going back to the start puts every token back; Reset
Camera brings gravity back.

The level that came with VIRTUE
-------------------------------
Models/Platformer/Platformer.json               the level (""Detector Climb"")
Events/Platformer/Platformer Events.json        its fireworks

Change these, or copy one and start your own: any model file in this data
folder's Models folder (or a folder inside it) shows up in the model list
the next time the menu opens. If one of these files is deleted, typing
the passphrase that unlocked them again puts it back (files already here
are never overwritten).

The format
----------
A level is an ordinary VIRTUE model file (format 4.0.0; the user guide
describes every component type). Every block, hexahedron, tube or toroid
is solid while walking with gravity, so those are the platforms. A level
adds:

  {""type"": ""token"", ""position"": [x, y, z]}
      A token to collect, placed like any component (in the header's
      units.length, times its scale). Tokens are counted in file order,
      from 0.

  ""finish_text"" in the header
      Shown when every token has been collected.

  ""event_file"" in the header
      The event file loaded with the level. When token N is collected,
      event N of that file plays (the fireworks); leave it out for none.

The player starts on the ground at (-10, 0, 0), facing the origin, and
walks at the usual speed (4 m/s). A jump rises about 2.5 m and carries
about 4 m forward on level ground, so keep steps under about 2.5 m high
and gaps under about 4 m. These are metres in the world: in a level with
""units"": {""length"": ""m""} and ""scale"": 1.0, as below, they're the file's
own numbers. While a level is played, the walk speed and the explode
slider stay at their defaults, so every level plays the same for
everyone. A short example:

{
 ""header"": {
  ""version"": ""4.0.0"",
  ""title"": ""My Level"",
  ""units"": {""length"": ""m""},
  ""scale"": 1.0,
  ""finish_text"": ""Well done!"",
  ""defaults"": {""block"": {""size"": [3, 1, 3], ""color"": ""#4d99ffcc""}}
 },
 ""components"": [
  {""type"": ""block"", ""name"": ""Step"", ""position"": [0, 0.5, 0]},
  {""type"": ""block"", ""name"": ""Ledge"", ""position"": [4, 2, 0]},
  {""type"": ""token"", ""position"": [0, 2, 0]},
  {""type"": ""token"", ""position"": [4, 3.5, 0]}
 ]
}
";
    }
}

namespace VirtueCore.Editor
{
    // The README.txt the platformer's pack writes next to its level
    // (Models/Platformer in the user's data folder; see LockedFilesBuild).
    internal static class PlatformerReadme
    {
        public const string Text =
@"VIRTUE platformer levels
========================

Any VIRTUE model file with ""token"" entries is a level: load it from the
model list, press Enable Gravity, and collect every token without landing
on the ground. Landing, turning gravity off or going back to the start
puts every token back.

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
A level is an ordinary VIRTUE model file (version 3.3.0; the user guide
describes every component type). Every block, hexahedron, tube or toroid
is solid while walking with gravity, so those are the platforms. A level
adds:

  {""type"": ""token"", ""position"": [x, y, z]}
      A token to collect, placed like any component (in the header's
      length_unit, times its scale). Tokens are counted in file order,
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
""length_unit"": ""m"" and ""scale"": 1.0, as below, they're the file's
own numbers. The secret code sets the usual speed; for a level loaded
from the model list, the menu's Movement Speed slider sets it (a faster
pace jumps farther, but no higher). A short example:

{
 ""header"": {
  ""version"": ""3.3.0"",
  ""title"": ""My Level"",
  ""length_unit"": ""m"",
  ""scale"": 1.0,
  ""finish_text"": ""Well done!""
 },
 ""components"": [
  {""type"": ""block"", ""name"": ""Step"", ""position"": [0, 0.5, 0], ""euler_angles_deg"": [0, 0, 0], ""size"": [3, 1, 3], ""color_rgba"": [0.3, 0.6, 1, 0.8]},
  {""type"": ""block"", ""name"": ""Ledge"", ""position"": [4, 2, 0], ""euler_angles_deg"": [0, 0, 0], ""size"": [3, 1, 3], ""color_rgba"": [0.3, 0.6, 1, 0.8]},
  {""type"": ""token"", ""position"": [0, 2, 0]},
  {""type"": ""token"", ""position"": [4, 3.5, 0]}
 ]
}
";
    }
}

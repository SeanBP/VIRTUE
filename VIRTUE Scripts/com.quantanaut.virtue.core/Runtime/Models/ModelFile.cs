using System;
using System.Collections.Generic;
using UnityEngine;
using VirtueCore.Shared;

namespace VirtueCore.Models
{
    public static class ModelFile
    {
        // Parses a model JSON file: FileFormat checks the version and turns
        // the file's fields into the ones Components has (defaults, colours,
        // rotation units), JsonUtility reads that, and the one field it can't
        // (a hexahedron's nested "vertices" array) is copied on from MiniJson.
        // A file that isn't format FileFormat.Version, or uses a field that
        // is no longer read, throws FormatException saying so.
        // path: the file's own path, so its includes can be found (a scene
        // file read without one can't include).
        public static ComponentListWrapper FromJson(string json, string path = null)
        {
            if (!(MiniJson.Parse(json) is Dictionary<string, object> root))
                throw new FormatException("not a model file (no JSON object)");
            if (SceneFormat.IsScene(root))
            {
#if VIRTUE_DEV
                // (a converted copy: its includes are read from its own folder tree)
                string source = DevSceneFiles.SourceOf(json);
                if (source != null) root = SceneFormat.ToOldModel(root, source, DevSceneFiles.ReadInclude);
                else
#endif
                root = path != null ? SceneFormat.ToOldModel(root, path, SceneFiles.ReadInclude) : SceneFormat.ToOldModel(root);
            }
            return FromRoot(root);
        }

        // A model layout (the old one, or SceneFormat's translation) read.
        public static ComponentListWrapper FromRoot(Dictionary<string, object> root)
        {
            FileFormat.NormalizeModel(root);

            ComponentListWrapper wrapper = JsonUtility.FromJson<ComponentListWrapper>(MiniJson.Serialize(root));
            if (wrapper?.header != null)
                wrapper.header.units_given = FileFormat.GivesUnits(root);
            if (wrapper?.components != null)
            {
                for (int i = 0; i < wrapper.components.Length; i++)
                    if (wrapper.components[i] != null)
                        // (an included part isn't numbered by its place here: see include_ref)
                        wrapper.components[i].listPosition = wrapper.components[i].list_position >= 0 ? wrapper.components[i].list_position
                            : string.IsNullOrEmpty(wrapper.components[i].include_ref) ? i : -1;
            }
            if (wrapper?.components == null ||
                !root.TryGetValue("components", out object componentsValue) ||
                !(componentsValue is List<object> components))
                return wrapper;

            // Both parsers walk the same "components" array in file order,
            // so entry i here is wrapper.components[i].
            int count = Math.Min(components.Count, wrapper.components.Length);
            for (int i = 0; i < count; i++)
            {
                if (components[i] is Dictionary<string, object> component &&
                    component.TryGetValue("vertices", out object verticesValue))
                {
                    wrapper.components[i].vertices = MiniJson.ReadPoints(verticesValue);
                }
            }

            return wrapper;
        }
    }
}

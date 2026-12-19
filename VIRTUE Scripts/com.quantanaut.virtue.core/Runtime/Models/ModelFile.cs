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
        public static ComponentListWrapper FromJson(string json)
        {
            if (!(MiniJson.Parse(json) is Dictionary<string, object> root))
                throw new FormatException("not a model file (no JSON object)");
            FileFormat.NormalizeModel(root);

            ComponentListWrapper wrapper = JsonUtility.FromJson<ComponentListWrapper>(MiniJson.Serialize(root));
            if (wrapper?.header != null)
                wrapper.header.units_given = FileFormat.GivesUnits(root);
            if (wrapper?.components != null)
            {
                for (int i = 0; i < wrapper.components.Length; i++)
                    if (wrapper.components[i] != null)
                        wrapper.components[i].listPosition = wrapper.components[i].list_position >= 0 ? wrapper.components[i].list_position : i;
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

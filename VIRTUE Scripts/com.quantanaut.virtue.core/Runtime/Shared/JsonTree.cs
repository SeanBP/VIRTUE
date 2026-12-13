using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace VirtueCore.Shared
{
    // Fills [Serializable] classes straight from a MiniJson tree, the way
    // JsonUtility.FromJson would from its text: public fields (and
    // [SerializeField] ones) not marked [NonSerialized], matched by name;
    // fields the tree doesn't have keep their initial values; a field of a
    // serializable class type is always created (as JsonUtility does), a
    // missing list or array stays as initialised; a value of the wrong kind
    // is skipped. Saves writing a big tree back out as text just so
    // JsonUtility can read it again.
    public static class JsonTree
    {
        private sealed class Slot
        {
            public FieldInfo field;
            public Type type;
        }

        private static readonly Dictionary<Type, Dictionary<string, Slot>> slots = new Dictionary<Type, Dictionary<string, Slot>>();
        private static readonly Dictionary<Type, List<Slot>> nested = new Dictionary<Type, List<Slot>>();

        public static T ToObject<T>(Dictionary<string, object> tree) where T : class, new() =>
            (T)ToObject(tree, typeof(T));

        private static Dictionary<string, Slot> SlotsOf(Type type)
        {
            if (slots.TryGetValue(type, out var s)) return s;
            s = new Dictionary<string, Slot>();
            var classes = new List<Slot>();
            foreach (FieldInfo f in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (f.IsNotSerialized || f.IsInitOnly) continue;
                if (!f.IsPublic && f.GetCustomAttribute<UnityEngine.SerializeField>() == null) continue;
                var slot = new Slot { field = f, type = f.FieldType };
                s[f.Name] = slot;
                if (IsSerializableClass(f.FieldType)) classes.Add(slot);
            }
            slots[type] = s;
            nested[type] = classes;
            return s;
        }

        private static bool IsSerializableClass(Type t) =>
            t.IsClass && t != typeof(string) && !t.IsArray && !typeof(IList).IsAssignableFrom(t) &&
            t.IsDefined(typeof(SerializableAttribute), false);

        private static object ToObject(Dictionary<string, object> tree, Type type)
        {
            object o = Activator.CreateInstance(type);
            var s = SlotsOf(type);
            foreach (var kv in tree)
            {
                if (!s.TryGetValue(kv.Key, out Slot slot)) continue;
                if (Convert(kv.Value, slot.type, out object v))
                    slot.field.SetValue(o, v);
            }
            foreach (Slot c in nested[type])
                if (c.field.GetValue(o) == null)
                    c.field.SetValue(o, Activator.CreateInstance(c.type));
            return o;
        }

        private static bool Convert(object value, Type t, out object result)
        {
            result = null;
            if (value == null) return false;
            if (t == typeof(float)) { if (value is double d) { result = (float)d; return true; } return false; }
            if (t == typeof(string)) { if (value is string str) { result = str; return true; } return false; }
            if (t == typeof(int)) { if (value is double d) { result = (int)d; return true; } return false; }
            if (t == typeof(bool)) { if (value is bool b) { result = b; return true; } return false; }
            if (t == typeof(double)) { if (value is double d) { result = d; return true; } return false; }
            if (t == typeof(long)) { if (value is double d) { result = (long)d; return true; } return false; }
            if (t == typeof(float[]))
            {
                if (!(value is List<object> list)) return false;
                var a = new float[list.Count];
                for (int i = 0; i < a.Length; i++) a[i] = list[i] is double d ? (float)d : 0f;
                result = a;
                return true;
            }
            if (t.IsArray)
            {
                if (!(value is List<object> list)) return false;
                Type e = t.GetElementType();
                Array a = Array.CreateInstance(e, list.Count);
                for (int i = 0; i < list.Count; i++)
                    if (Convert(list[i], e, out object v)) a.SetValue(v, i);
                    else if (IsSerializableClass(e)) a.SetValue(Activator.CreateInstance(e), i);
                result = a;
                return true;
            }
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
            {
                if (!(value is List<object> list)) return false;
                Type e = t.GetGenericArguments()[0];
                var l = (IList)Activator.CreateInstance(t, list.Count);
                bool cls = IsSerializableClass(e);
                for (int i = 0; i < list.Count; i++)
                {
                    if (Convert(list[i], e, out object v)) l.Add(v);
                    else l.Add(cls ? Activator.CreateInstance(e) : (e.IsValueType ? Activator.CreateInstance(e) : null));
                }
                result = l;
                return true;
            }
            if (IsSerializableClass(t))
            {
                if (!(value is Dictionary<string, object> dict)) return false;
                result = ToObject(dict, t);
                return true;
            }
            return false;
        }
    }
}

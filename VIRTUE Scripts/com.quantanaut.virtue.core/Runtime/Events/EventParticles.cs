using System;
using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Events
{
    // The spheres of an event file's particles: the header's (shown with
    // every event) and each event's own. Animate places and shows the ones
    // whose time has come for the current event time; everything else stays
    // hidden.
    //
    // A particle with a path is shown from time[0] to time[1] at its
    // path's position. An older header particle without one (ip, angle_rad)
    // moves in a straight line at the speed of light and reaches ip at t = 0,
    // shown only before the collision, as before.
    public sealed class EventParticles
    {
        private sealed class Item
        {
            public GameObject gameObject;
            public Renderer renderer;
            public EventPath path;
            public Vector3 ip;        // older particles: Unity world, metres (before display scale)
            public Vector3 direction;
        }

        private readonly List<Item> header = new List<Item>();
        private List<Item>[] perEvent = new List<Item>[0];
        private int shownEvent = -1;
        private float units = 1f;   // metres per file length unit
        private float scale = 1f;   // display scale
        private float lightSpeed = 0.299792458f;   // metres per file time unit

        public bool Any
        {
            get
            {
                if (header.Count > 0) return true;
                foreach (var list in perEvent)
                    if (list != null && list.Count > 0) return true;
                return false;
            }
        }

        // Clears everything and makes room for numEvents events' particles.
        // nsPerTimeUnit: the file's time_unit in ns (times are in that unit).
        public void Reset(int numEvents, float units, float scale, double nsPerTimeUnit = 1.0)
        {
            lightSpeed = (float)EventHeaderMath.SpeedOfLightMPerUnit(nsPerTimeUnit);
            DestroyAll();
            perEvent = new List<Item>[Math.Max(numEvents, 0)];
            for (int i = 0; i < perEvent.Length; i++)
                perEvent[i] = new List<Item>();
            this.units = units;
            this.scale = scale;
            shownEvent = -1;
        }

        public void AddHeader(List<Particle> particles, Func<float[], Material> makeMaterial)
        {
            Build(particles, header, "header particle", true, makeMaterial);
        }

        public void AddEvent(int eventIndex, List<Particle> particles, Func<float[], Material> makeMaterial)
        {
            if (eventIndex < 0 || eventIndex >= perEvent.Length) return;
            Build(particles, perEvent[eventIndex], "event " + eventIndex + ", particle", false, makeMaterial);
        }

        private void Build(List<Particle> particles, List<Item> into, string label, bool allowOlder,
            Func<float[], Material> makeMaterial)
        {
            if (particles == null) return;
            var made = new List<Item>();
            try
            {
                for (int j = 0; j < particles.Count; j++)
                {
                    Particle p = particles[j];
                    if (p == null) continue;
                    var item = new Item { path = p.path };
                    if (p.path == null)
                    {
                        if (!allowOlder && p.angle_rad != null && p.angle_rad.Length >= 2)
                            throw new FormatException(label + " " + j + ": needs a \"path\" and \"time\": [start, end] (ip and angle_rad only work for header particles)");
                        if (!allowOlder || p.angle_rad == null || p.angle_rad.Length < 2)
                            throw new FormatException(label + " " + j + ": needs a \"path\" and \"time\": [start, end]");
                        float[] ip = p.ip != null && p.ip.Length >= 3 ? p.ip : new float[] { 0f, 0f, 0f };
                        item.ip = new Vector3(-ip[0], ip[1], ip[2]) * units;
                        float a = p.angle_rad[0], b = p.angle_rad[1];
                        item.direction = new Vector3(-Mathf.Cos(b) * Mathf.Sin(a), Mathf.Sin(b), Mathf.Cos(b) * Mathf.Cos(a)).normalized;
                    }
                    item.gameObject = EventGeometry.CreateParticleSphere(p, units * scale, makeMaterial);
                    item.renderer = item.gameObject.GetComponent<Renderer>();
                    made.Add(item);
                }
            }
            catch
            {
                foreach (Item m in made)
                    if (m.gameObject != null) UnityEngine.Object.Destroy(m.gameObject);
                throw;
            }
            into.AddRange(made);
        }

        // Shows the header's and event eventIndex's particles at event time t
        // (in the file's time unit after the collision; negative before it).
        public void Animate(int eventIndex, float t)
        {
            if (shownEvent != eventIndex)
            {
                if (shownEvent >= 0 && shownEvent < perEvent.Length)
                    Hide(perEvent[shownEvent]);
                shownEvent = eventIndex;
            }
            Place(header, t);
            if (eventIndex >= 0 && eventIndex < perEvent.Length)
                Place(perEvent[eventIndex], t);
        }

        private void Place(List<Item> items, float t)
        {
            foreach (Item item in items)
            {
                if (item.gameObject == null) continue;
                bool visible;
                Vector3 world = Vector3.zero;
                if (item.path != null)
                {
                    visible = false;
                    if (item.path.Covers(t) && item.path.TryEvaluate(t, out Vector3 p))
                    {
                        visible = true;
                        world = new Vector3(-p.x, p.y, p.z) * units;   // file -> Unity: x mirrored
                    }
                }
                else
                {
                    visible = t < 0f;
                    world = item.ip + item.direction * (t * lightSpeed);
                }

                // (world is data space; the sphere lives in render space, see WorldOrigin)
                if (visible)
                    item.gameObject.transform.position = VirtueCore.Shared.WorldOrigin.ToRender(world * scale);
                if (item.renderer.enabled != visible)
                    item.renderer.enabled = visible;
            }
        }

        public void HideAll()
        {
            Hide(header);
            foreach (var list in perEvent)
                if (list != null) Hide(list);
        }

        private static void Hide(List<Item> items)
        {
            foreach (Item item in items)
                if (item.renderer != null && item.renderer.enabled)
                    item.renderer.enabled = false;
        }

        public void DestroyAll()
        {
            Destroy(header);
            foreach (var list in perEvent)
                if (list != null) Destroy(list);
            shownEvent = -1;
        }

        private static void Destroy(List<Item> items)
        {
            foreach (Item item in items)
                if (item.gameObject != null) UnityEngine.Object.Destroy(item.gameObject);
            items.Clear();
        }
    }
}

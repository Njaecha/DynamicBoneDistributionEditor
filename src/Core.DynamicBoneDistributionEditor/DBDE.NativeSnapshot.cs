using System;
using System.Collections.Generic;
using UnityEngine;

namespace DynamicBoneDistributionEditor
{
    /// <summary>
    /// Untouched MOD-native DynamicBone values, captured right after
    /// ChaAccessoryComponent.Initialize() — before DBE or DBDE applies any edit.
    /// Keyed by component instance (weak reference) so AAAPK parent binding and
    /// qualified-name changes never break the association, and destroyed
    /// accessories can be garbage-collected normally.
    /// </summary>
    internal static class NativeSnapshot
    {
        internal sealed class Values
        {
            public float Damping, Elasticity, Inertia, Radius, Stiffness, Weight;
            public DynamicBone.FreezeAxis FreezeAxis;
            public Vector3 Gravity, Force, EndOffset;
            public List<string> NotRolls, Exclusions;
            public Keyframe[] DampingDist, ElasticityDist, InertiaDist, RadiusDist, StiffnessDist;
        }

        private sealed class Entry
        {
            public readonly WeakReference Ref;
            public readonly Values Values;
            public Entry(DynamicBone db, Values v)
            {
                Ref = new WeakReference(db);
                Values = v;
            }
        }

        private static readonly List<Entry> _entries = new List<Entry>();


        internal static void Capture(DynamicBone db)
        {
            if (db == null || db.m_Root == null) return;
            for (int i = _entries.Count - 1; i >= 0; i--)
                if (!_entries[i].Ref.IsAlive) _entries.RemoveAt(i);
            for (int i = 0; i < _entries.Count; i++)
                if (ReferenceEquals(_entries[i].Ref.Target, db)) return;

            _entries.Add(new Entry(db, new Values
            {
                Damping = db.m_Damping,
                Elasticity = db.m_Elasticity,
                Inertia = db.m_Inert,
                Radius = db.m_Radius,
                Stiffness = db.m_Stiffness,
                Weight = db.m_Weight,
                FreezeAxis = db.m_FreezeAxis,
                Gravity = db.m_Gravity,
                Force = db.m_Force,
                EndOffset = db.m_EndOffset,
                NotRolls = Paths(db),
                Exclusions = Paths(db, true),
                DampingDist = CloneKeys(db.m_DampingDistrib),
                ElasticityDist = CloneKeys(db.m_ElasticityDistrib),
                InertiaDist = CloneKeys(db.m_InertDistrib),
                RadiusDist = CloneKeys(db.m_RadiusDistrib),
                StiffnessDist = CloneKeys(db.m_StiffnessDistrib)
            }));
        }

        /// <summary>
        /// Capture the accessory's untouched runtime values right before DBDE applies
        /// any edit. Runtime-only: never persisted to the card, so changes to the MOD
        /// itself are always picked up on the next load.
        /// </summary>
        internal static void CaptureSlot(ChaControl chaControl, int slot)
        {
            if (chaControl == null || slot < 0) return;
            var accs = chaControl.GetAccessoryComponent(slot);
            if (accs == null) return;
            var dbs = accs.GetComponentsInChildren<DynamicBone>(true);
            if (dbs == null) return;
            for (int i = 0; i < dbs.Length; i++)
            {
                var db = dbs[i];
                Capture(db);
            }
        }

        internal static Values TryGet(DynamicBone db)
        {
            if (db == null) return null;
            for (int i = 0; i < _entries.Count; i++)
            {
                object target = _entries[i].Ref.Target;
                if (ReferenceEquals(target, db)) return _entries[i].Values;
            }
            return null;
        }

        private static List<string> Paths(DynamicBone db, bool exclusions = false)
        {
            var transforms = exclusions ? db.m_Exclusions : db.m_notRolls;
            if (transforms == null || transforms.Count == 0 || db.m_Root == null)
                return new List<string>();
            var result = new List<string>();
            for (int i = 0; i < transforms.Count; i++)
            {
                var t = transforms[i];
                if (t == null) continue;
                string path = db.m_Root.GetPathToChild(t);
                if (!string.IsNullOrEmpty(path)) result.Add(path);
            }
            return result;
        }

        private static Keyframe[] CloneKeys(AnimationCurve curve)
        {
            if (curve == null || curve.keys == null || curve.keys.Length < 2) return null;
            return (Keyframe[])curve.keys.Clone();
        }
    }
}

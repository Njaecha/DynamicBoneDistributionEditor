using System;
using System.Collections.Generic;
using System.Linq;
using MessagePack;
using UnityEngine;

namespace DynamicBoneDistributionEditor
{
    /// <summary>
    /// Sparse NEW-FORMAT serialisation: only edited fields are written to the card.
    /// No *Initial baselines are stored — baselines come from the runtime
    /// NativeSnapshot on each load, so MOD parameter changes are always picked up
    /// and unedited fields can never write zeroed values to the card.
    /// Legacy full SerialisedEdit cards remain readable: a legacy field is applied
    /// only when its stored value actually differs from its stored initial value.
    /// </summary>
    internal static class SparseEdit
    {

        internal static byte[] Serialise(DBDEDynamicBoneEdit edit)
        {
            var map = new Dictionary<string, byte[]>();
            if (edit.distributions[0].IsEdited)
                map["DampingDistribution"] = MessagePackSerializer.Serialize(edit.distributions[0].value.Select(k => (SerialisableKeyframe)k).ToArray());
            if (edit.distributions[1].IsEdited)
                map["ElasticityDistribution"] = MessagePackSerializer.Serialize(edit.distributions[1].value.Select(k => (SerialisableKeyframe)k).ToArray());
            if (edit.distributions[2].IsEdited)
                map["InertiaDistribution"] = MessagePackSerializer.Serialize(edit.distributions[2].value.Select(k => (SerialisableKeyframe)k).ToArray());
            if (edit.distributions[3].IsEdited)
                map["RadiusDistribution"] = MessagePackSerializer.Serialize(edit.distributions[3].value.Select(k => (SerialisableKeyframe)k).ToArray());
            if (edit.distributions[4].IsEdited)
                map["StiffnessDistribution"] = MessagePackSerializer.Serialize(edit.distributions[4].value.Select(k => (SerialisableKeyframe)k).ToArray());
            if (edit.baseValues[0].IsEdited)
                map["DampingBaseValue"] = MessagePackSerializer.Serialize(edit.baseValues[0].value);
            if (edit.baseValues[1].IsEdited)
                map["ElasticityBaseValue"] = MessagePackSerializer.Serialize(edit.baseValues[1].value);
            if (edit.baseValues[2].IsEdited)
                map["InertiaBaseValue"] = MessagePackSerializer.Serialize(edit.baseValues[2].value);
            if (edit.baseValues[3].IsEdited)
                map["RadiusBaseValue"] = MessagePackSerializer.Serialize(edit.baseValues[3].value);
            if (edit.baseValues[4].IsEdited)
                map["StiffnessBaseValue"] = MessagePackSerializer.Serialize(edit.baseValues[4].value);
            if (edit.gravity.IsEdited)
                map["Gravity"] = MessagePackSerializer.Serialize(edit.gravity.value);
            if (edit.force.IsEdited)
                map["Force"] = MessagePackSerializer.Serialize(edit.force.value);
            if (edit.endOffset.IsEdited)
                map["EndOffset"] = MessagePackSerializer.Serialize(edit.endOffset.value);
            if (edit.freezeAxis.IsEdited)
                map["FreezeAxis"] = MessagePackSerializer.Serialize(edit.freezeAxis.value);
            if (edit.weight.IsEdited)
                map["Weight"] = MessagePackSerializer.Serialize(edit.weight.value);
            if (edit.notRolls.IsEdited)
                map["NotRolls"] = MessagePackSerializer.Serialize((List<string>)edit.notRolls);
            if (edit.Exclusions.IsEdited)
                map["Exclusions"] = MessagePackSerializer.Serialize((List<string>)edit.Exclusions);
            if (edit.IsActiveEdited())
                map["Active"] = MessagePackSerializer.Serialize(edit.active);
            return MessagePackSerializer.Serialize(new List<byte[]> { MessagePackSerializer.Serialize(map) });
        }

        internal static void Apply(DBDEDynamicBoneEdit edit, byte[] blob)
        {
            if (blob == null || blob.Length == 0) return;
            Dictionary<string, byte[]> sparse = null;
            try
            {
                sparse = MessagePackSerializer.Deserialize<Dictionary<string, byte[]>>(blob);
            }
            catch { }

            // Sparse format uses a map of edited field names only. Legacy full
            // SerialisedEdit also uses a map but carries *Initial and PrimaryLocation.
            bool isSparse = sparse != null && sparse.Count > 0 && !sparse.Keys.Any(k =>
                k.EndsWith("Initial", StringComparison.Ordinal) || k == "PrimaryLocation");

            if (isSparse)
            {
                foreach (var kv in sparse)
                {
                    switch (kv.Key)
                    {
                        case "DampingDistribution": SetDist(edit, 0, kv.Value); break;
                        case "ElasticityDistribution": SetDist(edit, 1, kv.Value); break;
                        case "InertiaDistribution": SetDist(edit, 2, kv.Value); break;
                        case "RadiusDistribution": SetDist(edit, 3, kv.Value); break;
                        case "StiffnessDistribution": SetDist(edit, 4, kv.Value); break;
                        case "DampingBaseValue": edit.baseValues[0].value = Read<float>(kv.Value); break;
                        case "ElasticityBaseValue": edit.baseValues[1].value = Read<float>(kv.Value); break;
                        case "InertiaBaseValue": edit.baseValues[2].value = Read<float>(kv.Value); break;
                        case "RadiusBaseValue": edit.baseValues[3].value = Read<float>(kv.Value); break;
                        case "StiffnessBaseValue": edit.baseValues[4].value = Read<float>(kv.Value); break;
                        case "Gravity": edit.gravity.value = Read<Vector3>(kv.Value); break;
                        case "Force": edit.force.value = Read<Vector3>(kv.Value); break;
                        case "EndOffset": edit.endOffset.value = Read<Vector3>(kv.Value); break;
                        case "FreezeAxis": edit.freezeAxis.value = Read<DynamicBone.FreezeAxis>(kv.Value); break;
                        case "Weight": edit.weight.value = Read<float>(kv.Value); break;
                        case "NotRolls": edit.notRolls = new EditableList<string>(Read<List<string>>(kv.Value), edit.notRolls.OrgList); break;
                        case "Exclusions": edit.Exclusions = new EditableList<string>(Read<List<string>>(kv.Value), edit.Exclusions.OrgList); break;
                        case "Active": edit.SetActive(Read<bool>(kv.Value)); break;
                    }
                }
                return;
            }

            // Legacy full SerialisedEdit: apply a field only when its own value
            // differed from its stored initial, so baked zero/blank baselines are ignored.
            SerialisedEdit legacy;
            try { legacy = MessagePackSerializer.Deserialize<SerialisedEdit>(blob); }
            catch (Exception ex)
            {
                DBDE.Logger.LogWarning("[DBDE] Could not read edit blob: " + ex.Message);
                return;
            }
            ApplyLegacyDist(edit, 0, legacy.DampingDistributionInitial, legacy.DampingDistribution);
            ApplyLegacyDist(edit, 1, legacy.ElasticityDistributionInitial, legacy.ElasticityDistribution);
            ApplyLegacyDist(edit, 2, legacy.InertiaDistributionInitial, legacy.InertiaDistribution);
            ApplyLegacyDist(edit, 3, legacy.RadiusDistributionInitial, legacy.RadiusDistribution);
            ApplyLegacyDist(edit, 4, legacy.StiffnessDistributionInitial, legacy.StiffnessDistribution);
            ApplyLegacy(ref edit.baseValues[0], legacy.DampingBaseValueInitial, legacy.DampingBaseValue);
            ApplyLegacy(ref edit.baseValues[1], legacy.ElasticityBaseValueInitial, legacy.ElasticityBaseValue);
            ApplyLegacy(ref edit.baseValues[2], legacy.InertiaBaseValueInitial, legacy.InertiaBaseValue);
            ApplyLegacy(ref edit.baseValues[3], legacy.RadiusBaseValueInitial, legacy.RadiusBaseValue);
            ApplyLegacy(ref edit.baseValues[4], legacy.StiffnessBaseValueInitial, legacy.StiffnessBaseValue);
            ApplyLegacy(ref edit.gravity, legacy.GravityInitial, legacy.Gravity);
            ApplyLegacy(ref edit.force, legacy.ForceInitial, legacy.Force);
            ApplyLegacy(ref edit.endOffset, legacy.EndOffsetInitial, legacy.EndOffset);
            ApplyLegacy(ref edit.freezeAxis, legacy.FreezeAxisInitial, legacy.FreezeAxis);
            ApplyLegacy(ref edit.weight, legacy.WeightInitial, legacy.Weight);
            ApplyLegacyList(edit.notRolls, legacy.NotRollsInitial, legacy.NotRolls);
            ApplyLegacyList(edit.Exclusions, legacy.ExclusionsInitial, legacy.Exclusions);
            if (legacy.Active != legacy.InitialActive) edit.SetActive(legacy.Active);
        }

        private static T Read<T>(byte[] bytes)
        {
            return MessagePackSerializer.Deserialize<T>(bytes);
        }

        private static void SetDist(DBDEDynamicBoneEdit edit, int kind, byte[] bytes)
        {
            var keys = MessagePackSerializer.Deserialize<SerialisableKeyframe[]>(bytes);
            if (keys != null) edit.distributions[kind].value = keys.Select(k => (Keyframe)k).ToArray();
        }

        private static void ApplyLegacy<T>(ref EditableValue<T> target, T initial, T value)
        {
            if (!new EditableValue<T>(initial, value).IsEdited) return;
            target.value = value;
        }

        private static void ApplyLegacyList(EditableList<string> target, List<string> initial, List<string> value)
        {
            var a = initial ?? new List<string>();
            var b = value ?? new List<string>();
            if (!new EditableList<string>(b, a).IsEdited) return;
            target.Clear();
            foreach (var item in b) target.Add(item);
        }

        private static void ApplyLegacyDist(DBDEDynamicBoneEdit edit, int kind, SerialisableKeyframe[] initial, SerialisableKeyframe[] value)
        {
            if (initial == null || value == null) return;
            var a = initial.Select(k => (Keyframe)k).ToArray();
            var b = value.Select(k => (Keyframe)k).ToArray();
            if (!new EditableValue<Keyframe[]>(a, b).IsEdited) return;
            edit.distributions[kind].value = b;
        }

    }
}

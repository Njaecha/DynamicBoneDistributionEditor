using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using KKAPI.Chara;

namespace DynamicBoneDistributionEditor
{
    /// <summary>
    /// Public migration API for plugins that need to write DBDE edits.
    /// Callers specify only the target bone and desired enabled state; DBDE owns
    /// qualified-name resolution, parameter inheritance, serialisation and saving.
    /// </summary>
    public static class DBDEApi
    {
        /// <summary>
        /// Set the enabled state (DBDE UI Toggle) of an accessory DynamicBone in the
        /// current coordinate. boneName may be the DynamicBone's root name (e.g. "base")
        /// or its full DBDE qualified name.
        /// </summary>
        /// <returns>false if the controller or the target bone does not exist; no edit is created.</returns>
        public static bool SetAccessoryEnabled(ChaControl chaControl, int slot, string boneName, bool enabled)
        {
            return SetAccessoryEnabled(chaControl, -1, slot, boneName, enabled);
        }

        /// <summary>
        /// Set the enabled state of an accessory DynamicBone in a specific coordinate.
        /// Updates both the live DBDE edit and the coordinate's DBDE extension data.
        /// </summary>
        public static bool SetAccessoryEnabled(ChaControl chaControl, int coordinate, int slot, string boneName, bool enabled)
        {
            if (chaControl == null || slot < 0 || string.IsNullOrEmpty(boneName)) return false;
            var ctrl = chaControl.GetComponent<DBDECharaController>();
            if (ctrl == null) return false;
            if (chaControl.chaFile == null || chaControl.chaFile.coordinate == null) return false;

            int coord = coordinate < 0 ? chaControl.fileStatus.coordinateType : coordinate;
            if (coord < 0 || coord >= chaControl.chaFile.coordinate.Length) return false;

            string qName = ResolveAccessoryQualifiedName(chaControl, slot, boneName);
            if (qName == null) return false;

            NativeSnapshot.CaptureSlot(chaControl, slot);
            Func<List<DynamicBone>> accessor = () => ctrl.WouldYouBeSoKindTohandMeTheDynamicBonePlease(qName, slot);
            var bones = accessor();
            if (bones == null || bones.Count == 0) return false;

            if (!ctrl.DistributionEdits.TryGetValue(coord, out var edits))
                ctrl.DistributionEdits[coord] = edits = new List<DBDEDynamicBoneEdit>();

            DBDEDynamicBoneEdit edit = edits.FirstOrDefault(e =>
                e.ReidentificationData is KeyValuePair<int, string> kvp && kvp.Key == slot && kvp.Value == qName);
            if (edit == null)
            {
                // The (accessor, EditHolder) overload hits DBDE's default ctor
                // (serialised = null), which inherits all curves, parameters and
                // PrimaryLocation from the real DynamicBone — never a zeroed shell.
                edit = new DBDEDynamicBoneEdit(
                    accessor,
                    new DBDEDynamicBoneEdit.EditHolder(ctrl))
                { ReidentificationData = new KeyValuePair<int, string>(slot, qName) };

                var parts = chaControl.chaFile.coordinate[coord]?.accessory?.parts;
                if (parts != null && slot < parts.Length)
                    edit.InitialActive = !parts[slot].noShake;
                edits.Add(edit);
            }

            edit.SetActive(enabled);
            ctrl.SaveCoordinateEdits(coord, chaControl.chaFile.coordinate[coord]);
            return true;
        }

        /// <summary>
        /// Resolve DBDE's qualified name for a DynamicBone on an accessory slot by its
        /// root name, or return the input if it is already a qualified name.
        /// </summary>
        public static string ResolveAccessoryQualifiedName(ChaControl chaControl, int slot, string boneName)
        {
            if (chaControl == null || slot < 0 || string.IsNullOrEmpty(boneName)) return null;
            if (boneName.Contains("/")) return boneName.TrimStart('/');

            var accs = chaControl.GetAccessoryComponent(slot);
            if (accs == null) return null;
            var db = accs.GetComponentsInChildren<DynamicBone>(true)
                .FirstOrDefault(d => d != null && d.m_Root != null && d.m_Root.name == boneName
                                     && DBDECharaController.BelongsToAccessory(d, accs));
            return db != null ? db.GetAccessoryQualifiedName() : null;
        }
    }
}

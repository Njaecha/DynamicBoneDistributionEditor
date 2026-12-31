using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using KKAPI;
using KKAPI.Chara;
using KKAPI.Maker;
using AnimationCurveEditor;
using ExtensibleSaveFormat;
using MessagePack;
using System.Collections;
using static Illusion.Game.Utils;
using DBDE.KK_Plugins.DynamicBoneEditor;
using BepInEx.Bootstrap;
using KKAPI.Studio;
using UnityEngine.UI;
using Illusion.Extensions;
using ADV.Commands.Chara;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace DynamicBoneDistributionEditor
{
    public class DBDECharaController : CharaCustomFunctionController
    {
        internal readonly Dictionary<int, List<DBDEDynamicBoneEdit>> DistributionEdits = new Dictionary<int, List<DBDEDynamicBoneEdit>>();

        // <outfit, [accessory edits, normal edits, DBE-Data]>
        internal readonly Dictionary<int, List<object>> DistributionEditsNotLoaded = new Dictionary<int, List<object>>();
        
        /// <summary>
        /// For each outfit, should take non-accessory bones into account?
        /// Default => always false.
        /// </summary>
        internal Dictionary<int, bool> NonAccessoryBonesActive = new Dictionary<int, bool>();

        // used to transfer plugin data from Coordinate Load Options temp character to the real characters.
        private static PluginData cloTransferPluginData; // for DBDE
        private static PluginData cloTransferPluginDataDBE; // for DBE

        private PluginData DBEData = null;

        // 已在 LoadData 中实际继承并烘焙为 DBDE 数据的坐标；保存时跳过这些坐标的 DBE 写回
        private readonly HashSet<int> _migratedDbeOutfits = new HashSet<int>();

        private bool _isLoading = false;
        public bool IsLoading { get => _isLoading; internal set => setIsLoading(value); }

        private void setIsLoading(bool value)
        {
            if (value && !_isLoading) StartCoroutine(endLoading(LoadIgnoreFrameCount));
            _isLoading = value;
        }

        private IEnumerator endLoading(int frameCount)
        {
            for (int i = 0; i < frameCount; i++)
            {
                DBDE.Logger.LogDebug($"DBDE Waiting for load to finish -> Frame {i + 1}/{frameCount}");
                yield return null;
            }
            IsLoading = false;
        }

        protected override void Awake()
        {
            LoadIgnoreFrameCount = MakerAPI.InsideMaker ? 5 : 2;
            IsLoading = true;
            LoadIgnoreFrameCount = 3;
            base.Awake();
        }

        protected override void OnReload(GameMode currentGameMode, bool maintainState)
        {
            IsLoading = true;

            _migratedDbeOutfits.Clear();
            DistributionEdits.Clear();
            DistributionEditsNotLoaded.Clear();

            PluginData data = GetExtendedData() ?? new PluginData();
            PluginData DBE_data = DBEData = ExtendedSave.GetExtendedDataById(MakerAPI.LastLoadedChaFile ?? ChaFileControl, "com.deathweasel.bepinex.dynamicboneeditor")
                ?? ExtendedSave.GetExtendedDataById(ChaFileControl, "com.deathweasel.bepinex.dynamicboneeditor");
            if (data == null && DBE_data == null) return;

            if (data.data.TryGetValue("NonAccessoryBonesActive", out var nonAccessoryBonesActive) &&
                nonAccessoryBonesActive != null)
            {
                NonAccessoryBonesActive = MessagePackSerializer.Deserialize<Dictionary<int,  bool>>((byte[])nonAccessoryBonesActive);
            }
            
            for (int cSet = 0; cSet < ChaControl.chaFile.coordinate.Length; cSet++)
            {
                List<KeyValuePair<KeyValuePair<int, string>, byte[]>> accessoryEdits = null;
                if (data != null && data.data.TryGetValue($"AccessoryEdits{cSet}", out var binaries) && binaries != null)
                {
                    accessoryEdits = MessagePackSerializer.Deserialize<List<KeyValuePair<KeyValuePair<int, string>, byte[]>>>((byte[])binaries);
                }
                List<KeyValuePair<string, byte[]>> normalEdits = null;
                if (data != null && data.data.TryGetValue($"NormalEdits{cSet}", out var binaries2) && binaries2 != null)
                {
                    normalEdits = MessagePackSerializer.Deserialize<List<KeyValuePair<string, byte[]>>>((byte[])binaries2);
                }
                List<DynamicBoneData> DBEEdits = new List<DynamicBoneData>();
                if (DBE_data != null && DBE_data.data.TryGetValue("AccessoryDynamicBoneData", out var binaries3) && binaries3 != null)
                {
                    DBDE.Logger.LogInfo($"Found DynamicBoneEditor data on outfit {cSet}. DBDE will try to load it...");
                    var x = MessagePackSerializer.Deserialize<List<DynamicBoneData>>((byte[])binaries3);
                    if (x != null) DBEEdits = x.Where(d => d.CoordinateIndex == cSet).ToList();
                }
                DistributionEditsNotLoaded.Add(cSet, new List<object> { accessoryEdits, normalEdits, DBEEdits });
            }
            base.OnReload(currentGameMode, maintainState);

        }

        protected override void OnCardBeingSaved(GameMode currentGameMode)
        {
            PluginData data = new PluginData();
            RefreshBoneList("Card Being Saved");

            Dictionary<int, List<KeyValuePair<KeyValuePair<int, string>, byte[]>>> ACC = new Dictionary<int, List<KeyValuePair<KeyValuePair<int, string>, byte[]>>>();
            Dictionary<int, List<KeyValuePair<string, byte[]>>> NORM = new Dictionary<int, List<KeyValuePair<string, byte[]>>>();

            // serialise edits list for current coordinate
            foreach (int key in DistributionEdits.Keys)
            {
                List<KeyValuePair<KeyValuePair<int, string>, byte[]>> accessoryEdits = new List<KeyValuePair<KeyValuePair<int, string>, byte[]>>();
                List<KeyValuePair<string, byte[]>> normalEdits = new List<KeyValuePair<string, byte[]>>();
                foreach (DBDEDynamicBoneEdit edit in DistributionEdits[key])
                {
                    // Only write real value differences: untouched auto-created placeholders
                    // must not become saved DBDE records (UI uses FromCardData to show edited).
                    if (!edit.HasValueDifference()) continue;
                    if (edit.ReidentificationData is KeyValuePair<int, string> rData)
                    {
                        accessoryEdits.Add(new KeyValuePair<KeyValuePair<int, string>, byte[]>(rData, edit.SerialiseAll()));
                    }
                    if (edit.ReidentificationData is string name && NonAccessoryBonesActive.TryGetValue(key, out bool outfitActive) && outfitActive)
                    {
                        normalEdits.Add(new KeyValuePair<string, byte[]>(name, edit.SerialiseAll()));
                    }
                }
                if (!accessoryEdits.IsNullOrEmpty()) ACC[key] = accessoryEdits;
                if (!normalEdits.IsNullOrEmpty()) NORM[key] = normalEdits;
                
            }
            // also take in account data in DistributionEditsNotLoaded
            foreach (int key in DistributionEditsNotLoaded.Keys)
            {
                List<KeyValuePair<KeyValuePair<int, string>, byte[]>> accessoryEdits = DistributionEditsNotLoaded[key][0] as List<KeyValuePair<KeyValuePair<int, string>, byte[]>>;
                List<KeyValuePair<string, byte[]>> normalEdits = DistributionEditsNotLoaded[key][1] as List<KeyValuePair<string, byte[]>>;

                if (!accessoryEdits.IsNullOrEmpty())
                {
                    if (ACC.ContainsKey(key)) ACC[key].AddRange(accessoryEdits);
                    else ACC[key] = accessoryEdits;
                }
                if (!normalEdits.IsNullOrEmpty() && NonAccessoryBonesActive.TryGetValue(key, out bool outfitActive) && outfitActive)
                {
                    if(NORM.ContainsKey(key)) NORM[key].AddRange(normalEdits);
                    else NORM[key] = normalEdits;
                }
            }
            
            foreach (int key in ACC.Keys) data.data.Add($"AccessoryEdits{key}", MessagePackSerializer.Serialize(ACC[key]));
            foreach (int key in NORM.Keys) data.data.Add($"NormalEdits{key}", MessagePackSerializer.Serialize(NORM[key]));
            data.data.Add("NonAccessoryBonesActive",  MessagePackSerializer.Serialize(NonAccessoryBonesActive));

            SetExtendedData(data);

            // DBE 插件未加载时，DBDE 原样写回卡内 DBE 扩展数据：
            // DBDE 的未编辑条目依赖 DBE 参数作为初始值，若保存时不再写回 DBE 键，
            // 除当前坐标外的动态骨参数会在下次读卡时全部回默认。
            // 开启「已迁移服装不写回 DBE 数据」后，仅写回尚未迁移坐标的 DBE 条目，
            // 已完整迁移为 DBDE NEW FORMAT 的坐标不再写回；不做任何主动删除。
            if (DBEData != null && !Chainloader.PluginInfos.ContainsKey("com.deathweasel.bepinex.dynamicboneeditor"))
            {
                if (DBDE.skipMigratedDbeDataWriteback != null && DBDE.skipMigratedDbeDataWriteback.Value)
                    WriteUnmigratedDbeData(ACC);
                else
                    WriteLegacyDbeData();
            }
        }

        private void WriteLegacyDbeData()
        {
            ExtendedSave.SetExtendedDataById(ChaFileControl, "com.deathweasel.bepinex.dynamicboneeditor", DBEData);
            if (MakerAPI.InsideMaker && MakerAPI.LastLoadedChaFile != null && !ReferenceEquals(MakerAPI.LastLoadedChaFile, ChaFileControl))
                ExtendedSave.SetExtendedDataById(MakerAPI.LastLoadedChaFile, "com.deathweasel.bepinex.dynamicboneeditor", DBEData);
        }

        /// <summary>
        /// 逐条核对 DBE 条目是否真的已落成本次即将写出的 DBDE NEW FORMAT 数据，
        /// 只有逐条确认迁移完成的条目才从 DBE 写回中剔除；其余一律原样写回。
        /// 仅凭 _migratedDbeOutfits（LoadData 跑过的坐标）判断会把未迁完的兜底一起停写。
        /// </summary>
        private void WriteUnmigratedDbeData(Dictionary<int, List<KeyValuePair<KeyValuePair<int, string>, byte[]>>> ACC)
        {
            if (DBEData == null ||
                !DBEData.data.TryGetValue("AccessoryDynamicBoneData", out var raw) || !(raw is byte[] bytes))
            {
                WriteLegacyDbeData();
                return;
            }
            List<DynamicBoneData> dbeItems;
            try { dbeItems = MessagePackSerializer.Deserialize<List<DynamicBoneData>>(bytes); }
            catch (Exception ex)
            {
                DBDE.Logger.LogWarning($"[DBDE] Could not parse DBE data for per-outfit writeback: {ex.Message}");
                WriteLegacyDbeData();
                return;
            }
            if (dbeItems == null || dbeItems.Count == 0)
            {
                WriteLegacyDbeData();
                return;
            }

            // 收集本次保存中确实为 NEW FORMAT 的 DBDE 条目键（坐标/槽位/骨骼末段名）。
            var migrated = new HashSet<string>();
            foreach (var kv in ACC)
            {
                if (kv.Value == null) continue;
                foreach (var entry in kv.Value)
                {
                    try
                    {
                        if (MessagePackSerializer.Deserialize<List<byte[]>>(entry.Value).Count != 1)
                            continue; // OLD FORMAT 不算迁移完成
                    }
                    catch { continue; }
                    string qName = entry.Key.Value;
                    if (string.IsNullOrEmpty(qName)) continue;
                    int slash = qName.LastIndexOf('/');
                    string boneName = slash >= 0 ? qName.Substring(slash + 1) : qName;
                    migrated.Add($"{kv.Key}/{entry.Key.Key}/{boneName}");
                }
            }

            var remaining = new List<DynamicBoneData>();
            var skippedOutfits = new HashSet<int>();
            foreach (var d in dbeItems)
            {
                string key = $"{d.CoordinateIndex}/{d.Slot}/{d.BoneName}";
                if (migrated.Contains(key))
                {
                    skippedOutfits.Add(d.CoordinateIndex);
                }
                else
                {
                    remaining.Add(d);
                }
            }
            int skipped = dbeItems.Count - remaining.Count;
            if (skipped == 0)
            {
                WriteLegacyDbeData();
                return;
            }

            if (remaining.Count == 0)
            {
                // 每一条 DBE 条目都已逐条确认存在对应 DBDE NEW FORMAT 数据：
                // 不再写回 DBE 扩展数据，也不主动删除任何数据。
                DBEData.data["AccessoryDynamicBoneData"] = MessagePackSerializer.Serialize(remaining);
                DBEData = null;
                DBDE.Logger.LogInfo($"[DBDE] Skipped DBE writeback for migrated outfit(s) [{string.Join(", ", skippedOutfits.OrderBy(c => c).Select(c => c.ToString()).ToArray())}]; {skipped} entries omitted.");
                return;
            }

            DBEData.data["AccessoryDynamicBoneData"] = MessagePackSerializer.Serialize(remaining);
            WriteLegacyDbeData();
            DBDE.Logger.LogInfo($"[DBDE] Skipped DBE writeback for migrated outfit(s) [{string.Join(", ", skippedOutfits.OrderBy(c => c).Select(c => c.ToString()).ToArray())}]; {skipped} entries omitted, {remaining.Count} kept.");
        }

        public void ReloadCoordianteData()
        {
            OnCoordinateBeingLoaded(ChaControl.nowCoordinate);
        }

        internal IEnumerator RemoveCloTransferPluginData()
        {
            yield return null;
            yield return null;
            cloTransferPluginData = null;
            cloTransferPluginDataDBE = null;
        }

        /// <summary>
        /// Checks if coordinateLoadOption is being used and if yes if accessories should be loaded or not
        /// </summary>
        /// <param name="loadAccessories">Should AccessoryData be loaded? Default: True</param>
        /// <param name="cMode">Is CoordinateLoadOption being used? Default: False</param>
        /// <param name="cloImportAccessories">The accessoriesSlots that should be loaded. Default: EmptyList</param>
        private void CheckCoordinateLoadOption(out bool loadAccessories, out bool cMode, out List<int> cloImportAccessories)
        {
            loadAccessories = true;
            cMode = false;
            cloImportAccessories = new List<int>(); // slots that are loaded new
            if (Chainloader.PluginInfos.ContainsKey("com.jim60105.kks.coordinateloadoption") || Chainloader.PluginInfos.ContainsKey("com.jim60105.kk.coordinateloadoption") )
            {
                DBDE.Logger.LogDebug("Coordinate Load Option detected");
                if (GameObject.Find("CoordinateTooglePanel")?.activeInHierarchy == true)
                {
                    DBDE.Logger.LogDebug("Coordinate Load Option enabled");
                    bool? accEnabled = GameObject.Find("CoordinateTooglePanel/accessories")?.GetComponent<Toggle>()?.isOn;
                    if (accEnabled == true)
                    {
                        DBDE.Logger.LogDebug("Coordinate Load Option accessory load enabled, entering compatibility mode");
                        cMode = true;

                        if (GameObject.Find("CoordinateTooglePanel/AccessoriesTooglePanel/BtnChangeAccLoadMode")?.GetComponentInChildren<Text>()?.text != "Replace Mode")
                        {
                            DBDE.Logger.LogMessage("DBDE WARNING: Add Mode is not supported! DBDE Data will not be loaded");
                            loadAccessories = false;
                        }

                        GameObject list = GameObject.Find("CoordinateTooglePanel/AccessoriesTooglePanel/scroll/Viewport/Content");
                        for (int i = 0; i < list.transform.childCount; i++)
                        {
                            GameObject item = list.transform.GetChild(i).gameObject;
                            bool? isOn = item.GetComponent<Toggle>()?.isOn;
                            bool isEmpty = item.transform.Find("Label")?.gameObject.GetComponent<Text>()?.text == "Empty";

                            if (isOn == true && !isEmpty)
                            {
                                cloImportAccessories.Add(i);
                            }
                        }

                    }
                    else if (accEnabled == false)
                    {
                        DBDE.Logger.LogDebug("Coordinate Load Option accessory load disabled -> do not load new DBDE accessory data.");
                        loadAccessories = false;
                    }
                }
            }
        }

        /// <summary>
        /// Gets the DBE-Plugin data if DynamicBoneEditor is NOT installed, else returns null.
        /// </summary>
        /// <param name="coordinate"></param>
        /// <returns></returns>
        private PluginData GrabDBEPluginData(ChaFileCoordinate coordinate)
        {
            return ExtendedSave.GetExtendedDataById(coordinate, "com.deathweasel.bepinex.dynamicboneeditor"); // load data from DynamicBoneEditor
        }

        protected override void OnCoordinateBeingLoaded(ChaFileCoordinate coordinate)
        {
            IsLoading = true;
            CheckCoordinateLoadOption(out bool loadAccessories, out bool cMode, out List<int> cloImportAccessories);

            // Maker partial coordinate load fix
            if (MakerAPI.InsideAndLoaded)
            {
                // dont load accessories if the checkbox is not set
                DBDE.Logger.LogDebug("Coordinate Load Option accessory load disabled -> do not load new DBDE accessory data.");
                if (GameObject.Find("cosFileControl")?.GetComponentInChildren<ChaCustom.CustomFileWindow>()?.tglCoordeLoadAcs.isOn == false) loadAccessories = false;
            }

            #region TranserferData Logic
            PluginData data = null;
            PluginData DBE_data = null;
            if (cMode)
            {
                // if CoordinateLoadOption is being used and no TransferData exsits -> must be loading the MainChara right now
                if (cloTransferPluginData != null)
                {
                    DBDE.Logger.LogDebug("Using DBDE Data from Transfer");
                    data = cloTransferPluginData;
                }
                else // if no TransferData exists -> must be loading the DummyChara right now
                {
                    data = cloTransferPluginData = GetCoordinateExtendedData(coordinate); // write DBDE Data from DummyChara into transfer
                    DBDE.Logger.LogDebug("Setting DBDE TransferData");
                    if (cloTransferPluginData != null)
                    {
                        // remove transfer plugindata after load is finished; Coroutine cannot be started on *this* as it's being destroyed by clo too early
                        DBDE.Instance.StartCoroutine(RemoveCloTransferPluginData());
                    }
                }

                if (cloTransferPluginDataDBE != null)
                {
                    DBDE.Logger.LogDebug("Using DBE Data from Transfer");
                    DBE_data = cloTransferPluginDataDBE;
                }
                else 
                {
                    DBE_data = cloTransferPluginDataDBE = GrabDBEPluginData(coordinate); // write DBE Data from DummyChara into transfer
                    DBDE.Logger.LogDebug("Setting DBE TransferData");
                    if (cloTransferPluginDataDBE != null)
                    {
                        DBDE.Instance.StartCoroutine(RemoveCloTransferPluginData());
                    }
                }
            }
            else
            {
                data = GetCoordinateExtendedData(coordinate);
                DBE_data = GrabDBEPluginData(coordinate);
            }
            #endregion

            // at this point we should have DBDE Data and/or DBE Data from either the Outfit being loaded or transferred from the DummyCharacter

            if (data == null && DBE_data == null) return;

            if (data != null && data.data.TryGetValue("NonAccessoryBonesActive", out object nonAccessoryBonesActive))
            {
                NonAccessoryBonesActive.Add(ChaControl.fileStatus.coordinateType, (bool)nonAccessoryBonesActive);
            }

            List<KeyValuePair<string, byte[]>> normalEdits = null;
            if (data != null && data.data.TryGetValue("NormalEdits", out var binaries2) && binaries2 != null)
            {
                normalEdits = MessagePackSerializer.Deserialize<List<KeyValuePair<string, byte[]>>>((byte[])binaries2);
            }
            List<KeyValuePair<KeyValuePair<int, string>, byte[]>> accessoryEdits = null;
            if (loadAccessories && data != null && data.data.TryGetValue("AccessoryEdits", out var binaries) && binaries != null)
            {
                accessoryEdits = MessagePackSerializer.Deserialize<List<KeyValuePair<KeyValuePair<int, string>, byte[]>>>((byte[])binaries);
                if (cMode && !accessoryEdits.IsNullOrEmpty())
                {
                    accessoryEdits = accessoryEdits.Where(x => cloImportAccessories.Contains(x.Key.Key)).ToList(); // keep only edits of which the accessory slot is being loaded
                }
            }
            List<DynamicBoneData> DBEEdits = new List<DynamicBoneData>();
            if (loadAccessories && DBE_data != null && DBE_data.data.TryGetValue("AccessoryDynamicBoneData", out var binaries3) && binaries3 != null)
            {
                DBDE.Logger.LogInfo($"Found DynamicBoneEditor data on outfit {ChaControl.fileStatus.coordinateType}. DBDE will try to load it...");
                DBEEdits = MessagePackSerializer.Deserialize<List<DynamicBoneData>>((byte[])binaries3);
                if (cMode && !DBEEdits.IsNullOrEmpty())
                {
                    DBEEdits = DBEEdits.Where(x => cloImportAccessories.Contains(x.Slot)).ToList(); // keep only edits of which the accessory slot is being loaded
                }
            }
            DBDE.UI.Close();
            StartCoroutine(LoadData(ChaControl.fileStatus.coordinateType, accessoryEdits, normalEdits, DBEEdits, true));
            base.OnCoordinateBeingLoaded(coordinate);
        }

        protected override void OnCoordinateBeingSaved(ChaFileCoordinate coordinate)
        {
            PluginData data = new PluginData();
            RefreshBoneList("Coordinate Being Saved");
            // serialise edits list for current coordinate
            List<KeyValuePair<KeyValuePair<int, string>, byte[]>> accessoryEdits = new List<KeyValuePair<KeyValuePair<int, string>, byte[]>>();
            List<KeyValuePair<string, byte[]>> normalEdits = new List<KeyValuePair<string, byte[]>>();
            foreach(DBDEDynamicBoneEdit edit in DistributionEdits[ChaControl.fileStatus.coordinateType])
            {
                if (!edit.HasValueDifference()) continue;
                if (edit.ReidentificationData is KeyValuePair<int, string> rData)
                {
                    accessoryEdits.Add(new KeyValuePair<KeyValuePair<int, string>, byte[]>(rData, edit.SerialiseAll()));
                }
                if (edit.ReidentificationData is string name && NonAccessoryBonesActive.TryGetValue(ChaControl.fileStatus.coordinateType, out bool outfitActive) && outfitActive)
                {
                    normalEdits.Add(new KeyValuePair<string, byte[]>(name, edit.SerialiseAll()));
                }
            }
            data.data.Add("AccessoryEdits", MessagePackSerializer.Serialize(accessoryEdits));
            data.data.Add("NormalEdits", MessagePackSerializer.Serialize(normalEdits));
            data.data.Add("NonAccessoryBonesActive", NonAccessoryBonesActive.TryGetValue(ChaControl.fileStatus.coordinateType, out bool b) && b);

            SetCoordinateExtendedData(coordinate, data);

            base.OnCoordinateBeingSaved(coordinate);
        }

        protected override void Update()
        {
            int cSet = ChaControl.fileStatus.coordinateType;

            // start load coroutine if current outfit has data in the collection of not loaded data.
            if (DistributionEditsNotLoaded.Count > 0 && DistributionEditsNotLoaded.Keys.Contains(cSet))
            {
                List<KeyValuePair<KeyValuePair<int, string>, byte[]>> accessoryEdits = null;
                List<KeyValuePair<string, byte[]>> normalEdits = null;
                List<DynamicBoneData> DBEEdits = null;
                if (DistributionEditsNotLoaded[cSet][0] is List<KeyValuePair<KeyValuePair<int, string>, byte[]>> a) accessoryEdits = a;
                if (DistributionEditsNotLoaded[cSet][1] is List<KeyValuePair<string, byte[]>> b) normalEdits = b;
                if (DistributionEditsNotLoaded[cSet][2] is List<DynamicBoneData> c) DBEEdits = c;
                StartCoroutine(LoadData(cSet, accessoryEdits, normalEdits, DBEEdits));
                DistributionEditsNotLoaded.Remove(cSet);
            }


            if (DistributionEdits.ContainsKey(ChaControl.fileStatus.coordinateType))
            {
                foreach(var edit in DistributionEdits[ChaControl.fileStatus.coordinateType])
                {
                    edit.UpdateActiveStack();
                }
            }
            base.Update();
        }

        internal void ClothesChanged(GameObject clothGO)
        {
            if (IsLoading) return;
            DBDE.UI.UpdateUIWhileOpen = false;
            
            _dynamicBoneCache.Clear();
            RefreshBoneList($"Clothes Changed (clothing part: {clothGO.name})");

            List<DynamicBone> clothDBs = clothGO.GetComponentsInChildren<DynamicBone>(true).ToList();

            if (DistributionEdits.ContainsKey(ChaControl.fileStatus.coordinateType))
            {
                foreach (var edit in DistributionEdits[ChaControl.fileStatus.coordinateType])
                {
                    DynamicBone db = clothDBs.Find(b => b.m_Root.name == edit.PrimaryDynamicBone.m_Root.name);
                    if (db)
                    {
                        edit.ReferInitialsToDynamicBone(db);
                        edit.ApplyAll();
                    }
                    edit.UpdateActiveStack();
                }
            }
            DBDE.UI.UpdateUIWhileOpen = true;
        }

        internal void CoordinateChangeEvent()
        {
            if (!DistributionEdits.ContainsKey(ChaControl.fileStatus.coordinateType)) return;
            DBDE.UI.UpdateUIWhileOpen = false;
            StartCoroutine(ApplyCurrentDelayed());
        }

        private void ApplyAllDbdeEdits(string callSource = null)
        {
            DBDE.Logger.LogVerbose($"Calling ApplyALl() for all DynamicBoneEdits for outfit {ChaControl.fileStatus.coordinateType} on character {ChaControl.chaFile.GetFancyCharacterName()} ({callSource})");
            if (!DistributionEdits.TryGetValue(ChaControl.fileStatus.coordinateType, out var edits)) return;
            for (int i = 0; i < edits.Count; i++)
            {
                DBDEDynamicBoneEdit edit = edits[i];
                edit.MultiBoneFix();
                edit.ApplyAll();
            }
        }

        private IEnumerator ApplyCurrentDelayed()
        {
            while (IsLoading) yield return null;

            if (KKAPI.Studio.StudioAPI.InsideStudio)
            {
                yield return null;
                yield return null;
            }
            DBDE.Logger.LogDebug($"Applying Data for outfit {ChaControl.fileStatus.coordinateType} on character {ChaControl.chaFile.GetFancyCharacterName()} (from Delayed)");
            RefreshBoneList("From ApplyCurrent Delayed (see above)");
            ApplyAllDbdeEdits("from  Delayed");
            DBDE.UI.UpdateUIWhileOpen = true;
        }

        public int LoadIgnoreFrameCount = 3;

        private IEnumerator LoadData(int outfit, List<KeyValuePair<KeyValuePair<int, string>, byte[]>> accessoryEdits, List<KeyValuePair<string, byte[]>> normalEdits, List<DynamicBoneData> DBE_Data, bool outfitLoad = false)
        {
            void NewAccessoryEditWithoutDBEData(KeyValuePair<KeyValuePair<int, string>, byte[]> x)
            {
                var sEditL = MessagePackSerializer.Deserialize<List<byte[]>>(x.Value);
                if (sEditL.Count > 1) // Old serialisation format
                {
                    DBDE.Logger.LogVerbose($"Creating new Accessory Dynamic Bone Edit for Outfit={outfit} Slot={x.Key.Key} BoneName={x.Key.Value.Split('/').Last()} using OLD FORMAT");
                    DistributionEdits[outfit].Add(new DBDEDynamicBoneEdit(() => WouldYouBeSoKindTohandMeTheDynamicBonePlease(x.Key.Value, x.Key.Key), new DBDEDynamicBoneEdit.EditHolder(this), x.Value) { ReidentificationData = x.Key });
                }
                else
                {
                    DBDE.Logger.LogVerbose($"Creating new Accessory Dynamic Bone Edit for Outfit={outfit} Slot={x.Key.Key} BoneName={x.Key.Value.Split('/').Last()} using NEW FORMAT");
                    SerialisedEdit sEdit = MessagePackSerializer.Deserialize<SerialisedEdit>(sEditL.First());
                    DistributionEdits[outfit].Add(new DBDEDynamicBoneEdit(() => WouldYouBeSoKindTohandMeTheDynamicBonePlease(x.Key.Value, x.Key.Key), new DBDEDynamicBoneEdit.EditHolder(this), sEdit) { ReidentificationData = x.Key }); 
                }
            }
            
            void NewNormalEditWithoutDBEData(KeyValuePair<string, byte[]> x)
            {
                var sEditL = MessagePackSerializer.Deserialize<List<byte[]>>(x.Value);
                if (sEditL.Count > 1) // Old serialisation format
                {
                    DBDE.Logger.LogVerbose($"Creating new Body Dynamic Bone Edit for Outfit={outfit} BoneName={x.Key.Split('/').Last()} using OLD FORMAT");
                    DistributionEdits[outfit].Add(new DBDEDynamicBoneEdit(() => WouldYouBeSoKindTohandMeTheDynamicBonePlease(x.Key), new DBDEDynamicBoneEdit.EditHolder(this), x.Value) { ReidentificationData = x.Key });
                }
                else
                {
                    DBDE.Logger.LogVerbose($"Creating new Body Dynamic Bone Edit for Outfit={outfit} BoneName={x.Key.Split('/').Last()} using NEW FORMAT");
                    SerialisedEdit sEdit = MessagePackSerializer.Deserialize<SerialisedEdit>(sEditL.First());
                    DistributionEdits[outfit].Add(new DBDEDynamicBoneEdit(() => WouldYouBeSoKindTohandMeTheDynamicBonePlease(x.Key), new DBDEDynamicBoneEdit.EditHolder(this), sEdit) { ReidentificationData = x.Key }); 
                }
            }
            
            while (IsLoading) yield return null;

            if (KKAPI.Studio.StudioAPI.InsideStudio)
            {
                yield return null;
                yield return null;
            }

            while (!ChaControl || !ChaControl.objHead)
                yield return null;

            if (!DistributionEdits.ContainsKey(outfit)) DistributionEdits.Add(outfit, new List<DBDEDynamicBoneEdit>());

            // A card can contain both a NEW FORMAT and a legacy OLD FORMAT entry for the same key.
            // Deserialising the legacy entry afterwards captures the already-disabled runtime state as
            // InitialActive, making a saved disable show up as unedited OFF. Prefer the newer entry.
            if (!accessoryEdits.IsNullOrEmpty())
            {
                var newFormatKeys = new HashSet<KeyValuePair<int, string>>();
                foreach (var x in accessoryEdits)
                {
                    try
                    {
                        if (MessagePackSerializer.Deserialize<List<byte[]>>(x.Value).Count == 1)
                            newFormatKeys.Add(x.Key);
                    }
                    catch (Exception ex)
                    {
                        DBDE.Logger.LogWarning($"Could not inspect accessory edit format for slot {x.Key.Key}: {ex.Message}");
                    }
                }
                if (newFormatKeys.Count > 0)
                {
                    var cleaned = new List<KeyValuePair<KeyValuePair<int, string>, byte[]>>(accessoryEdits.Count);
                    foreach (var x in accessoryEdits)
                    {
                        if (newFormatKeys.Contains(x.Key))
                        {
                            try
                            {
                                if (MessagePackSerializer.Deserialize<List<byte[]>>(x.Value).Count != 1) continue;
                            }
                            catch { continue; }
                        }
                        cleaned.Add(x);
                    }
                    accessoryEdits = cleaned;
                }
            }

            if (!accessoryEdits.IsNullOrEmpty() || !DBE_Data.IsNullOrEmpty())
            {
                if (!accessoryEdits.IsNullOrEmpty())
                {
                    DBDE.Logger.LogVerbose("Loading Accessories");
                    foreach(KeyValuePair<KeyValuePair<int, string>, byte[]> x in accessoryEdits)
                    {
                        // remove old Edit so that new one can take its place but keep remaining edits
                        if (!DistributionEdits[outfit].IsNullOrEmpty()) DistributionEdits[outfit].RemoveAll(d => d.ReidentificationData.Equals(x.Key)); 
                        if (DBE_Data != null) // If DBE Data available
                        {
                            // find DynamicBoneData for this accessory
                            List<DynamicBoneData> searchResults = DBE_Data.FindAll(data => outfit == data.CoordinateIndex && x.Key.Key == data.Slot && x.Key.Value.EndsWith(data.BoneName));
                            // warn if multiple things found
                            if (!searchResults.IsNullOrEmpty() && searchResults.Count > 1) DBDE.Logger.LogWarning($"Found multiple DynamicBoneData saved on the card that match Outfit={outfit} Slot={x.Key.Key} BoneName={x.Key.Value.Split('/').Last()}. Using first entry.");
                            
                            if (!searchResults.IsNullOrEmpty()) // if something was found
                            {
                                var sEditL = MessagePackSerializer.Deserialize<List<byte[]>>(x.Value);
                                if (sEditL.Count > 1) // old if data has old format. New format will not load both at the same time.
                                {
                                    DBDE.Logger.LogVerbose($"Creating new Accessory Dynamic Bone Edit for Outfit={outfit} Slot={x.Key.Key} BoneName={x.Key.Value.Split('/').Last()} using OLD FORMAT | WITH DBE DATA");
                                    DistributionEdits[outfit].Add(new DBDEDynamicBoneEdit(() => WouldYouBeSoKindTohandMeTheDynamicBonePlease(x.Key.Value, x.Key.Key), new DBDEDynamicBoneEdit.EditHolder(this), x.Value, searchResults[0]) { ReidentificationData = x.Key }); // new Edit with DBE data
                                }
                                else // new format should already have everything the DBE contains
                                {
                                    DBDE.Logger.LogVerbose($"Creating new Accessory Dynamic Bone Edit for Outfit={outfit} Slot={x.Key.Key} BoneName={x.Key.Value.Split('/').Last()} using NEW FORMAT");
                                    SerialisedEdit sEdit = MessagePackSerializer.Deserialize<SerialisedEdit>(sEditL.First());
                                    DistributionEdits[outfit].Add(new DBDEDynamicBoneEdit(() => WouldYouBeSoKindTohandMeTheDynamicBonePlease(x.Key.Value, x.Key.Key), new DBDEDynamicBoneEdit.EditHolder(this), sEdit, searchResults[0]) { ReidentificationData = x.Key });
                                }
                                DBE_Data.RemoveAll(searchResults.Contains); // remove from list because we already loaded the edit here
                            }
                            else NewAccessoryEditWithoutDBEData(x);
                        }
                        else NewAccessoryEditWithoutDBEData(x);
                    }
                }
                if (!DBE_Data.IsNullOrEmpty()) // if DBE data still contains entries that haven't been loaded together with DBDE data, create Edits for them
                {
                    DBDE.Logger.LogVerbose("Loading DBE Data");
                    foreach (var data in DBE_Data.Where(data => data.CoordinateIndex == outfit))
                    {
                        // try to find the bone that DynamicBoneEditor meant
                        List<DynamicBone> foundDBs = ChaControl.GetAccessoryComponent(data.Slot)?.GetComponentsInChildren<DynamicBone>(true)?.ToList().FindAll(db => db.m_Root && db.m_Root.name == data.BoneName);
                        if (foundDBs.IsNullOrEmpty())
                        {
                            DBDE.Logger.LogWarning($"Found zero DynamicBones matching Name={data.BoneName} on Slot {data.Slot}  (Outfit {outfit}). Skipping enrty.");
                            continue;
                        }
                        if (foundDBs.Count > 1) DBDE.Logger.LogWarning($"Found multiple DynamicBones matching Name={data.BoneName} on Slot {data.Slot}  (Outfit {outfit}). Using first entry.");

                        int slot = data.Slot;
                        string qName = foundDBs[0].GetAccessoryQualifiedName();
                        // remove old Edit so that new one can take its place but keep remaining edits
                        if (!DistributionEdits[outfit].IsNullOrEmpty()) DistributionEdits[outfit].RemoveAll(d => d.ReidentificationData is KeyValuePair<int, string> kvp && kvp.Key == slot && kvp.Value == qName);
                        if (qName.IsNullOrEmpty()) DBDE.Logger.LogError($"Couldn't retrieve Accessory Qualified Name for DynamicBone with BasicName={data.BoneName} on Slot {data.Slot}  (Outfit {outfit}). Skipping Entry.");
                        else 
                        {
                            DBDE.Logger.LogVerbose($"Creating new Accessory Dynamic Bone Edit for Outfit={outfit} Slot={data.Slot} BoneName={data.BoneName} using OLD FORMAT | ONLY DBE DATA");
                            DistributionEdits[outfit].Add(new DBDEDynamicBoneEdit(() => WouldYouBeSoKindTohandMeTheDynamicBonePlease(qName, slot), new DBDEDynamicBoneEdit.EditHolder(this), null, data) { ReidentificationData = new KeyValuePair<int, string>(slot, qName) }); // new Edit with only DBE data
                        }
                    }
                }
            }
            if (normalEdits != null)
            {
                DBDE.Logger.LogVerbose("Loading Normal Edits");
                foreach(KeyValuePair<string, byte[]> x in normalEdits)
                {
                    // remove old Edit so that new one can take its place but keep remaining edits
                    if (!DistributionEdits[outfit].IsNullOrEmpty()) DistributionEdits[outfit].RemoveAll(d => d.ReidentificationData.Equals(x.Key));
                    NewNormalEditWithoutDBEData(x);
                }
            }

            // 饰品动态骨的 InitialActive 基准取该坐标该饰品槽的原生启用态 (!noShake)，
            // 不用历史数据中把运行时已禁用态烘成的 InitialActive=False，
            // 否则该条目会被误判为「未编辑 OFF」显示白色，需手动点一下才变紫。
            if (outfit >= 0 && outfit < ChaControl.chaFile.coordinate.Length)
            {
                var parts = ChaControl.chaFile.coordinate[outfit].accessory?.parts;
                if (parts != null)
                {
                    foreach (var edit in DistributionEdits[outfit])
                    {
                        if (edit.ReidentificationData is KeyValuePair<int, string> kvp &&
                            kvp.Key >= 0 && kvp.Key < parts.Length)
                        {
                            edit.InitialActive = !parts[kvp.Key].noShake;
                        }
                    }
                }
            }

            DBDE.Logger.LogDebug($"Applying Data for outfit {outfit} on character {ChaControl.chaFile.GetFancyCharacterName()}");
            for (int i = 0; i < DistributionEdits[outfit].Count; i++)
            {
                DistributionEdits[outfit][i].ApplyAll();
            }
            // 该坐标已实际完成 DBDE 加载/烘焙，保存时不再写回其 DBE 条目
            _migratedDbeOutfits.Add(outfit);
            // Rebuild the full bone list with untouched placeholders so an already-open
            // UI refreshes without having to close and reopen the window.
            RefreshBoneList("From LoadData");
        }

        internal void AccessoryChangedEvent(int slot)
        {
            _dynamicBoneCache.Clear();
            RefreshBoneList("Accessory Changed");
            if (DistributionEdits.TryGetValue(ChaControl.fileStatus.coordinateType, out List<DBDEDynamicBoneEdit> distributionEdit))
            {
                foreach (var edit in distributionEdit)
                {
                    edit.UpdateActiveStack(true);
                    //edit.MultiBoneFix();
                    edit.ApplyAll();
                }
            }
        }

        internal void AccessoryTransferredEvent(int source, int destination)
        {
            StartCoroutine(AccessoryTransferredDelayed(source, destination));
        }

        private IEnumerator AccessoryTransferredDelayed(int source, int destination)
        {
            DBDE.UI.UpdateUIWhileOpen = false;
            
            yield return null;
            yield return null;

            ChaAccessoryComponent sourceAccessComp = ChaControl.GetAccessoryComponent(source);
            ChaAccessoryComponent destinationAccessComp = ChaControl.GetAccessoryComponent(destination);
            if (sourceAccessComp && destinationAccessComp)
            {
                DynamicBone[] sourceDBs = sourceAccessComp.GetComponentsInChildren<DynamicBone>();
                DynamicBone[] destDBs = destinationAccessComp.GetComponentsInChildren<DynamicBone>();
                for (int i = 0; i < destDBs.Length; i++)
                {
                    // data used for DBAccessor
                    sourceDBs[i].TryGetAccessoryQualifiedName(out string name);
                    int newSlot = destination;
                    // find according DBDE Data on the source accessory
                    DBDEDynamicBoneEdit sourceEdit = DistributionEdits[ChaControl.fileStatus.coordinateType].Find(dbde => dbde.ReidentificationData is KeyValuePair<int, string> kvp && kvp.Key == source && kvp.Value == name);
                    // add new DBDE Data for DynamicBone on the destination accessory, while copying the DBDE data. 
                    DistributionEdits[ChaControl.fileStatus.coordinateType].Add(new DBDEDynamicBoneEdit(() => WouldYouBeSoKindTohandMeTheDynamicBonePlease(name, newSlot), new DBDEDynamicBoneEdit.EditHolder(this), sourceEdit, false) { ReidentificationData = new KeyValuePair<int, string>(newSlot, name) });
                    sourceEdit.MultiBoneFix();
                    sourceEdit.ApplyAll();
                }
            }
            
            StartCoroutine(RefreshBoneListDelayed());
            ApplyAllDbdeEdits("from Accessory Transferred");
            DBDE.UI.UpdateUIWhileOpen = true;
        }

        internal void AccessoryCopiedEvent(int sourceOutfit, int destinationOutfit, IEnumerable<int> slots)
        {
            // 源服装本会话可能尚未切过去加载（DistributionEdits 中没有它），
            // 但原始扩展数据始终在 ChaFileControl 上，可直接照搬，因此不能提前 return。
            StartCoroutine(AccessoryCopiedDelayed(sourceOutfit, destinationOutfit, slots?.ToList() ?? new List<int>()));
        }

        /// <summary>
        /// 按被复制的槽位从源坐标扩展数据和卡级数据收集原始 DBDE 条目（NEW FORMAT 优先、同键去重）。
        /// 直接照搬原始二进制条目，不依赖源服装是否已加载或运行时动态骨是否存在。
        /// </summary>
        private List<KeyValuePair<KeyValuePair<int, string>, byte[]>> CollectRawAccessoryEdits(
            ChaFileCoordinate coordinate, int outfit, HashSet<int> slotSet)
        {
            var collected = new List<KeyValuePair<KeyValuePair<int, string>, byte[]>>();
            PluginData coordData = GetCoordinateExtendedData(coordinate);
            if (coordData != null && coordData.data.TryGetValue("AccessoryEdits", out var coordBin) && coordBin is byte[] cb)
            {
                try
                {
                    var parsed = MessagePackSerializer.Deserialize<List<KeyValuePair<KeyValuePair<int, string>, byte[]>>>(cb);
                    if (parsed != null) collected.AddRange(parsed);
                }
                catch (Exception ex) { DBDE.Logger.LogWarning($"[DBDE] Could not read source coordinate edits: {ex.Message}"); }
            }
            PluginData cardData = GetExtendedData();
            if (cardData != null && cardData.data.TryGetValue($"AccessoryEdits{outfit}", out var cardBin) && cardBin is byte[] ckb)
            {
                try
                {
                    var parsed = MessagePackSerializer.Deserialize<List<KeyValuePair<KeyValuePair<int, string>, byte[]>>>(ckb);
                    if (parsed != null) collected.AddRange(parsed);
                }
                catch (Exception ex) { DBDE.Logger.LogWarning($"[DBDE] Could not read source card edits: {ex.Message}"); }
            }

            var newFormatKeys = new HashSet<KeyValuePair<int, string>>();
            foreach (var x in collected)
            {
                try { if (MessagePackSerializer.Deserialize<List<byte[]>>(x.Value).Count == 1) newFormatKeys.Add(x.Key); }
                catch { }
            }
            var result = new List<KeyValuePair<KeyValuePair<int, string>, byte[]>>();
            var seen = new HashSet<KeyValuePair<int, string>>();
            foreach (var x in collected)
            {
                if (!slotSet.Contains(x.Key.Key) || !seen.Add(x.Key)) continue;
                if (newFormatKeys.Contains(x.Key))
                {
                    try { if (MessagePackSerializer.Deserialize<List<byte[]>>(x.Value).Count != 1) continue; }
                    catch { continue; }
                }
                result.Add(x);
            }
            return result;
        }

        /// <summary>
        /// DBE 未安装时 DBE 键由 DBDE 接管写回：把被复制槽位的 DBE 旧条目克隆到目标坐标，
        /// 并清除目标坐标中同 (Slot, BoneName) 的旧条目，避免重复；DBE 已安装时不动它的键。
        /// </summary>
        private void CopyDbeEntriesForCopiedAccessories(int sourceOutfit, int destinationOutfit, HashSet<int> slotSet)
        {
            if (Chainloader.PluginInfos.ContainsKey("com.deathweasel.bepinex.dynamicboneeditor")) return;
            PluginData dbeData = DBEData ?? ExtendedSave.GetExtendedDataById(ChaFileControl, "com.deathweasel.bepinex.dynamicboneeditor");
            if (dbeData == null || !dbeData.data.TryGetValue("AccessoryDynamicBoneData", out var raw) || !(raw is byte[] bytes)) return;
            List<DynamicBoneData> items;
            try { items = MessagePackSerializer.Deserialize<List<DynamicBoneData>>(bytes); }
            catch (Exception ex) { DBDE.Logger.LogWarning($"[DBDE] Could not parse DBE data for accessory copy: {ex.Message}"); return; }
            if (items == null) return;

            var toCopy = items.Where(d => d.CoordinateIndex == sourceOutfit && slotSet.Contains(d.Slot)).ToList();
            if (toCopy.Count == 0) return;

            var destKeys = new HashSet<string>(toCopy.Select(d => d.Slot + "/" + d.BoneName));
            items.RemoveAll(d => d.CoordinateIndex == destinationOutfit && destKeys.Contains(d.Slot + "/" + d.BoneName));
            foreach (var src in toCopy)
            {
                DynamicBoneData clone;
                try { clone = MessagePackSerializer.Deserialize<DynamicBoneData>(MessagePackSerializer.Serialize(src)); }
                catch { clone = new DynamicBoneData(destinationOutfit, src.Slot, src.BoneName); }
                clone.CoordinateIndex = destinationOutfit;
                items.Add(clone);
            }
            DBEData = dbeData;
            dbeData.data["AccessoryDynamicBoneData"] = MessagePackSerializer.Serialize(items);
            WriteLegacyDbeData();
            DBDE.Logger.LogInfo($"[DBDE] Copied {toCopy.Count} DBE legacy entry/entries from outfit {sourceOutfit} to {destinationOutfit}.");
        }

        private IEnumerator AccessoryCopiedDelayed(int sourceOutfit, int destinationOutfit, List<int> slots)
        {
            DBDE.UI.UpdateUIWhileOpen = false;
            if (KKAPI.KoikatuAPI.GetCurrentGameMode() != GameMode.Studio)
            {
                yield return null;
                yield return null;
            }

            var slotSet = new HashSet<int>(slots);
            var coords = ChaFileControl?.coordinate;
            if (coords == null || sourceOutfit < 0 || sourceOutfit >= coords.Length ||
                destinationOutfit < 0 || destinationOutfit >= coords.Length)
            {
                DBDE.UI.UpdateUIWhileOpen = true;
                yield break;
            }

            // 1) 照搬源服装被复制槽位的原始 DBDE 编辑条目
            var copiedRawEdits = CollectRawAccessoryEdits(coords[sourceOutfit], sourceOutfit, slotSet);

            // 2) 若目标服装本会话已加载，同步内存里的编辑列表（只处理运行时能找到动态骨的条目）
            if (DistributionEdits.TryGetValue(destinationOutfit, out var destLoadedEdits))
            {
                var sourceEdits = new List<DBDEDynamicBoneEdit>();
                var seen = new HashSet<KeyValuePair<int, string>>();
                if (DistributionEdits.TryGetValue(sourceOutfit, out var loadedSourceEdits))
                {
                    foreach (var edit in loadedSourceEdits)
                        if (edit.ReidentificationData is KeyValuePair<int, string> kv && slotSet.Contains(kv.Key) && seen.Add(kv))
                            sourceEdits.Add(edit);
                }
                foreach (var raw in copiedRawEdits)
                {
                    if (!seen.Add(raw.Key)) continue;
                    try
                    {
                        var parts = MessagePackSerializer.Deserialize<List<byte[]>>(raw.Value);
                        Func<List<DynamicBone>> accessor = () => WouldYouBeSoKindTohandMeTheDynamicBonePlease(raw.Key.Value, raw.Key.Key);
                        var dbs = accessor();
                        if (dbs == null || dbs.Count == 0) continue;
                        DBDEDynamicBoneEdit e = parts.Count == 1
                            ? new DBDEDynamicBoneEdit(accessor, new DBDEDynamicBoneEdit.EditHolder(this), MessagePackSerializer.Deserialize<SerialisedEdit>(parts[0]))
                            : new DBDEDynamicBoneEdit(accessor, new DBDEDynamicBoneEdit.EditHolder(this), raw.Value);
                        e.ReidentificationData = raw.Key;
                        sourceEdits.Add(e);
                    }
                    catch (Exception ex) { DBDE.Logger.LogWarning($"[DBDE] Could not instantiate copied edit for slot {raw.Key.Key}: {ex.Message}"); }
                }
                var keys = new HashSet<KeyValuePair<int, string>>(
                    sourceEdits.Select(e => e.ReidentificationData).OfType<KeyValuePair<int, string>>());
                destLoadedEdits.RemoveAll(edit => edit.ReidentificationData is KeyValuePair<int, string> kv && keys.Contains(kv));
                foreach (var edit in sourceEdits)
                    destLoadedEdits.Add(new DBDEDynamicBoneEdit(edit.AccessorFunction, new DBDEDynamicBoneEdit.EditHolder(this), edit, false) { ReidentificationData = edit.ReidentificationData });
            }

            // 3) 直接照搬原始条目到目标坐标扩展数据：保留目标服装其他槽位与 NormalEdits 等键
            PluginData targetData = GetCoordinateExtendedData(coords[destinationOutfit]) ?? new PluginData();
            var existingEdits = new List<KeyValuePair<KeyValuePair<int, string>, byte[]>>();
            if (targetData.data.TryGetValue("AccessoryEdits", out var targetBin) && targetBin is byte[] tb)
            {
                try
                {
                    var parsed = MessagePackSerializer.Deserialize<List<KeyValuePair<KeyValuePair<int, string>, byte[]>>>(tb);
                    if (parsed != null) existingEdits.AddRange(parsed);
                }
                catch (Exception ex) { DBDE.Logger.LogWarning($"[DBDE] Could not read destination coordinate edits: {ex.Message}"); }
            }
            existingEdits.RemoveAll(x => slotSet.Contains(x.Key.Key));
            existingEdits.AddRange(copiedRawEdits);
            targetData.data["AccessoryEdits"] = MessagePackSerializer.Serialize(existingEdits);
            SetCoordinateExtendedData(coords[destinationOutfit], targetData);

            // 4) 目标服装未加载时，同步未加载缓存，确保切装加载与保存卡片都拿到合并后的全部编辑
            if (!DistributionEdits.ContainsKey(destinationOutfit))
            {
                if (!DistributionEditsNotLoaded.TryGetValue(destinationOutfit, out var notLoaded))
                {
                    notLoaded = new List<object> { null, null, new List<DynamicBoneData>() };
                    DistributionEditsNotLoaded.Add(destinationOutfit, notLoaded);
                }
                notLoaded[0] = existingEdits;
                if (notLoaded[1] == null)
                {
                    var normalEdits = new List<KeyValuePair<string, byte[]>>();
                    if (targetData.data.TryGetValue("NormalEdits", out var normalBin) && normalBin is byte[] nb)
                    {
                        try
                        {
                            var parsed = MessagePackSerializer.Deserialize<List<KeyValuePair<string, byte[]>>>(nb);
                            if (parsed != null) normalEdits.AddRange(parsed);
                        }
                        catch { }
                    }
                    notLoaded[1] = normalEdits;
                }
            }

            // 5) DBE 未安装时把对应的 DBE 旧数据一并搬过去；DBE 已安装则不碰它的键
            CopyDbeEntriesForCopiedAccessories(sourceOutfit, destinationOutfit, slotSet);

            StartCoroutine(RefreshBoneListDelayed());
            DBDE.UI.UpdateUIWhileOpen = true;
        }

        private IEnumerator AccessoryCopiedDelayed(int sourceOutfit, int destinationOutfit, IEnumerable<int> slots)
        {
            DBDE.UI.UpdateUIWhileOpen = false;
            if (KKAPI.KoikatuAPI.GetCurrentGameMode() != GameMode.Studio)
            {
                yield return null;
                yield return null;
            }

            if (!DistributionEdits.ContainsKey(destinationOutfit))
            {
                DistributionEdits.Add(destinationOutfit, new List<DBDEDynamicBoneEdit>());
            }
            // we have to remove edits from the destination that match the ReidentificationData, else the data will double.
            List<KeyValuePair<int, string>> identDataBeingCopied = DistributionEdits[sourceOutfit]
                .Where(edit => edit.ReidentificationData is KeyValuePair<int, string> kv && slots.Contains(kv.Key))
                .Select(edit => edit.ReidentificationData is KeyValuePair<int, string> pair ? pair : default).ToList();
            DistributionEdits[destinationOutfit].RemoveAll(edit => edit.ReidentificationData is KeyValuePair<int, string> kv && identDataBeingCopied.Any(ident => ident.Key == kv.Key && ident.Value == kv.Value));
            
            DistributionEdits[sourceOutfit]
                .Where(edit => edit.ReidentificationData is KeyValuePair<int, string> kv && slots.Contains(kv.Key)) // only Edits that match the copied slots
                .ToList()
                // add a new DBDEDynamicBoneEdit with the same accessor (slot stays the same), same identifier (slot) and the same values
                .ForEach(edit => DistributionEdits[destinationOutfit].Add(new DBDEDynamicBoneEdit(edit.AccessorFunction, new DBDEDynamicBoneEdit.EditHolder(this), edit, false) { ReidentificationData = edit.ReidentificationData }));
            
            StartCoroutine(RefreshBoneListDelayed());
            DBDE.UI.UpdateUIWhileOpen = true;
        }

        public void OpenDBDE()
        {
            RefreshBoneList("UI Open");
            DBDE.UI.Open(() => DistributionEdits[ChaControl.fileStatus.coordinateType], () => RefreshBoneList("UI Button"));
            DBDE.UI.TitleAppendix = ChaControl.chaFile.GetFancyCharacterName();
            DBDE.UI.referencedChara = this;
        }

        public IEnumerator RefreshBoneListDelayed()
        {
            yield return null;
            RefreshBoneList("From Delayed");
        }

        private void RefreshBoneList(string callSource, bool removeDeadOnes = true)
        {
            if (IsLoading) return;

            int outfit = ChaControl.fileStatus.coordinateType;

            DBDE.Logger.LogDebug($"Refreshing Bone List on {ChaControl.chaFile.GetFancyCharacterName()} - Outfit {outfit} | removeDead {removeDeadOnes} | callSource {callSource}");

            if (!DistributionEdits.ContainsKey(outfit))
            {
                DistributionEdits.Add(outfit, new List<DBDEDynamicBoneEdit>());
            }
            if (outfit != ChaControl.fileStatus.coordinateType) return;

            // == add new DBDEDynamicBoneEdits for found DBs that dont have a according DBDEDynamicBoneEdit.
            // == splitup between accessories and body/cloth dynamic bones to reduce possibility for ambiguous results in the getDynamicBone method.

            // for non accessory dynamic bones, only if the outfit has them activated.
            if (NonAccessoryBonesActive.TryGetValue(ChaControl.fileStatus.coordinateType, out bool active) && active)
            {
                List<KeyValuePair<string, DynamicBone>> nonAccDBs = ChaControl.GetComponentsInChildren<DynamicBone>(true)
                    .Where(db => db.GetComponentsInParent<ChaAccessoryComponent>(true).IsNullOrEmpty() && db.TryGetChaControlQualifiedName(out _) && db.m_Root )
                    .Select(db => new KeyValuePair<string, DynamicBone>(db.GetChaControlQualifiedName(), db))
                    .GroupBy(pair => pair.Key)
                    .Select(group => group.First())
                    .ToList();

                nonAccDBs.Where(pair => !DistributionEdits[outfit].Any(a => a.ReidentificationData is string q && q==pair.Key))
                    .ToList().ForEach(pair => {
                        DistributionEdits[outfit].Add(new DBDEDynamicBoneEdit(() => WouldYouBeSoKindTohandMeTheDynamicBonePlease(pair.Key), new DBDEDynamicBoneEdit.EditHolder(this)) { ReidentificationData = pair.Key }); 
                    });
            }
            

            var handledComponents = new List<ChaAccessoryComponent>();
            for(int i = 0; i < ChaControl.infoAccessory.Length; i++)
            {
                HandleAccessoryComponent(i);
            }


            // == remove only untouched placeholders whose dynamic bones could not be found anymore.
            // Real edits must never be deleted at runtime: a temporarily unresolved DynamicBone
            // during a coordinate switch is not a removed accessory.
            if (removeDeadOnes) DistributionEdits[outfit].RemoveAll(a => {
                if (a.IsEdited()) return false;
                if (a.DynamicBones.IsNullOrEmpty() || a.DynamicBones.All(d => !d))
                {
                    string print = "";
                    if (a.ReidentificationData is KeyValuePair<int, string> acc) print = $"{acc.Key} -> {acc.Value}";
                    else if (a.ReidentificationData is string nor) print = nor;
                    DBDE.Logger.LogDebug($"Outfit{outfit} - Removed: {print}");
                    return true;
                }
                else
                {
                    if (a.DynamicBones.Any(d => !d)) _dynamicBoneCache.Clear(); // dead bone stuck in cache
                }
                return false;
            });
            return;

            /*
            // == order list so that it matches the output of GetComponentsInChildren()
            DynamicBone[] foundDBs = ChaControl.GetComponentsInChildren<DynamicBone>(true);
            // AI generated this, idk if this works...
            DistributionEdits[outfit] = DistributionEdits[outfit]
                .Join(foundDBs.Select(
                    (b, i) => new { B = b, Index = i }),
                    a => a.DynamicBone,
                    tmp => tmp.B,
                    (a, tmp) => new { A = a, tmp.Index })
                .OrderBy(x => x.Index)
                .Select(x => x.A)
                .ToList();
            */
            // DistributionEdits[outfit].ForEach(d => d.ReferToDynamicBone()); // sync all with their dynamic bones

            // for accessory dynamic bones
            
            
            List<DynamicBone> HandleAccessoryComponent(int slot)
            {
                DBDE.Logger.LogVerbose($"Handling Accessory Component {slot}");
                ChaAccessoryComponent accs = ChaControl.GetAccessoryComponent(slot);
                
                if (!accs || handledComponents.Contains(accs)) return new List<DynamicBone>();

                List<ChaAccessoryComponent> childAccessories = accs.GetComponentsInChildren<ChaAccessoryComponent>(true).ToList();
                childAccessories.Remove(accs); // ComponentInChildren finds itself. 
                
                
                var dynamicBonesHandledByChildAccessoryComponents = new List<DynamicBone>();
                if (childAccessories.Any())
                {
                    DBDE.Logger.LogVerbose($"    Found Child Accessories: {childAccessories.Join(c =>  c.name, " | ")}");
                    // recursive call to Handle the child accessory component first and keep track of the bones that where already processed
                    childAccessories.ForEach(childAccs =>
                    {
                        dynamicBonesHandledByChildAccessoryComponents.AddRange(HandleAccessoryComponent(Array.IndexOf(ChaControl.cusAcsCmp, childAccs)));
                    });
                }

                // get all dynamic bones under that accessory
                List<DynamicBone> dynamicBones = accs.GetComponentsInChildren<DynamicBone>(true).ToList();
                DBDE.Logger.LogVerbose($"    Found DynamicBones ({accs.name}): {dynamicBones.Join(c =>  c.transform.name, " | ")}");
                // remove any bones that have already been handled by children of the accessory
                if (dynamicBonesHandledByChildAccessoryComponents.Any())
                {
                    dynamicBones.RemoveAll(entry => dynamicBonesHandledByChildAccessoryComponents.Contains(entry));
                    DBDE.Logger.LogVerbose($"    Removing the following because they have been handled before ({accs.name}): {dynamicBonesHandledByChildAccessoryComponents.Join(c =>  c.transform.name, " | ")}");
                }

                var dynamicBonesCopy = new List<DynamicBone>(dynamicBones);
                
                // get all dynamic bones that have their m_Root located under that accessory (normal)
                List<DynamicBone> aDynamicBones = dynamicBones
                    .Where(db =>
                        db.m_Root
                        && db.TryGetAccessoryQualifiedName(out string name)
                        && !name.IsNullOrEmpty()
                    ).ToList();
                dynamicBones.RemoveAll(db => aDynamicBones.Contains(db));
                // grab AccessoryQualifiedName and remove duplicates
                List<KeyValuePair<string, DynamicBone>> aDynamicBonesFiltered = aDynamicBones.Select(db => new KeyValuePair<string, DynamicBone>(db.GetAccessoryQualifiedName(), db)).GroupBy(kvp => kvp.Key).Select(group => group.First()).ToList();
                // remove those that already have a DBDEDynamicBoneEdit
                aDynamicBonesFiltered.RemoveAll(namdAndDB => DistributionEdits[outfit].Any(edit =>
                    (edit.ReidentificationData is KeyValuePair<int, string> slotAndName) && slotAndName.Key == slot && slotAndName.Value == namdAndDB.Key
                ));
                if (!aDynamicBonesFiltered.IsNullOrEmpty())
                {
                    // add DBDEs for those remaining
                    aDynamicBonesFiltered.ForEach(nameAndDB =>
                    {
                        DistributionEdits[outfit].Add(new DBDEDynamicBoneEdit(() => WouldYouBeSoKindTohandMeTheDynamicBonePlease(nameAndDB.Key, slot), new DBDEDynamicBoneEdit.EditHolder(this)) { ReidentificationData = new KeyValuePair<int, string>(slot, nameAndDB.Key) });
                    });
                }

                // get all dynamic bones that have their m_Root located somewhere else (c2a accessories)
                List<DynamicBone> nDynamicBones = dynamicBones
                    .Where( db =>
                        db.m_Root
                        && db.TryGetChaControlQualifiedName(out string name)
                        && !name.IsNullOrEmpty()
                    ).ToList();
                // grab ChaControlQualifiedName and remove duplicates
                List<KeyValuePair<string, DynamicBone>> nDynamicBonesFiltered = nDynamicBones.Select(db => new KeyValuePair<string, DynamicBone>(db.GetChaControlQualifiedName(), db)).GroupBy(kvp => kvp.Key).Select(group => group.First()).ToList();
                // remove those that already have a DBDEDynamicBoneEdit
                nDynamicBonesFiltered.RemoveAll(namdAndDB => DistributionEdits[outfit].Any(edit =>
                    (edit.ReidentificationData is string name) && name == namdAndDB.Key
                ));
                if (!nDynamicBonesFiltered.IsNullOrEmpty())
                {
                    // add DBDEs for those remaining
                    nDynamicBonesFiltered.ForEach(nameAndDB =>
                    {
                        DistributionEdits[outfit].Add(new DBDEDynamicBoneEdit(() => WouldYouBeSoKindTohandMeTheDynamicBonePlease(nameAndDB.Key), new DBDEDynamicBoneEdit.EditHolder(this)) { ReidentificationData = nameAndDB.Key });
                    });
                }
                
                handledComponents.Add(accs); // Add this component to the list to mark it as handled
                return dynamicBonesCopy;
            }
        }

        private readonly Dictionary<int, Dictionary<string, List<DynamicBone>>> _dynamicBoneCache = new Dictionary<int, Dictionary<string, List<DynamicBone>>>();

        private List<DynamicBone> WouldYouBeSoKindTohandMeTheDynamicBonePlease(string identificationName, int? slot = null)
        {
            if (identificationName.StartsWith("/")) identificationName = identificationName.Remove(0, 1);
            
            if (_dynamicBoneCache.TryGetValue(slot ?? -1, out Dictionary<string, List<DynamicBone>> a) && a.TryGetValue(identificationName, out List<DynamicBone> dBones) && !dBones.IsNullOrEmpty() && !dBones.Any(d =>  !d || !d.m_Root)) return dBones;

            List<DynamicBone> searchList;
            if (slot.HasValue) searchList = ChaControl.GetAccessoryComponent(slot.Value)?.GetComponentsInChildren<DynamicBone>(true)?
                    .Where(db => db.m_Root && db.TryGetAccessoryQualifiedName(out string n) && n == identificationName)
                    .Select(db => new KeyValuePair<string, DynamicBone>(db.gameObject.name, db))
                    .GroupBy(pair => pair.Key)
                    .Select(group => group.First().Value)
                    .ToList();

            else searchList = ChaControl.GetComponentsInChildren<DynamicBone>(true)?
                    .Where(db => db.m_Root && !db.TryGetAccessoryQualifiedName(out _) && db.TryGetChaControlQualifiedName(out string n) && n == identificationName)
                    .Select(db => new KeyValuePair<string, DynamicBone>(db.gameObject.name, db))
                    .GroupBy(pair => pair.Key)
                    .Select(group => group.First().Value)
                    .ToList();

            if (searchList.IsNullOrEmpty()) return null;
            
            if (!_dynamicBoneCache.ContainsKey(slot ?? -1)) _dynamicBoneCache[slot ?? -1] = new Dictionary<string, List<DynamicBone>>();
            _dynamicBoneCache[slot ?? -1][identificationName] = searchList;

            return searchList;
        }
    }
}


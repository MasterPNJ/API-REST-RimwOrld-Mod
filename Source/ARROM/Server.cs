using Newtonsoft.Json;
using RimWorld;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using Verse;
using Verse.AI;

namespace ARROM
{
    public class ApiHandler
    {
        public static readonly object TickSyncLock = new object();

        // ---------- Core getters ----------
        public Pawn get_pawn(int id)
        {
            Pawn q = PawnsFinder.AllMaps_Spawned.FirstOrDefault(p => p.thingIDNumber == id);
            if (q == null) throw new Exception($"pawn {id} not found.");
            return q;
        }

        public Thing get_thing(int id)
        {
            var map = Find.CurrentMap;
            var q = map?.listerThings?.AllThings?.FirstOrDefault(t => t.thingIDNumber == id);
            if (q == null) throw new Exception($"thing {id} not found.");
            return q;
        }

        // ---------- Data endpoints (as methods; Server routes call them) ----------

        public string storage()
        {
            Map map = Find.CurrentMap;
            var storages = new List<object>();

            var zones = map.zoneManager?.AllZones?.OfType<Zone_Stockpile>() ?? Enumerable.Empty<Zone_Stockpile>();
            foreach (var zone in zones)
            {
                storages.Add(new { name = zone.label, items = CountThings(zone?.slotGroup) });
            }

            var buildings = map.listerBuildings?.allBuildingsColonist?.OfType<Building_Storage>() ?? Enumerable.Empty<Building_Storage>();
            foreach (var building in buildings)
            {
                storages.Add(new { name = building.LabelCap, items = CountThings(building?.slotGroup) });
            }

            return JsonConvert.SerializeObject(storages, Formatting.Indented);
        }

        public string storage_detail()
        {
            Map map = Find.CurrentMap;
            var storages = new List<object>();

            var zones = map.zoneManager?.AllZones?.OfType<Zone_Stockpile>() ?? Enumerable.Empty<Zone_Stockpile>();
            foreach (var zone in zones)
            {
                var items = zone?.slotGroup?.HeldThings?.Select(t => new { id = t.thingIDNumber, def = t.def?.defName, stack_count = t.stackCount }) ?? Enumerable.Empty<object>();
                storages.Add(new { name = zone.label, items = items.ToList() });
            }

            var buildings = map.listerBuildings?.allBuildingsColonist?.OfType<Building_Storage>() ?? Enumerable.Empty<Building_Storage>();
            foreach (var building in buildings)
            {
                var items = building?.slotGroup?.HeldThings?.Select(t => new { id = t.thingIDNumber, def = t.def?.defName, stack_count = t.stackCount }) ?? Enumerable.Empty<object>();
                storages.Add(new { name = building.LabelCap, items = items.ToList() });
            }

            return JsonConvert.SerializeObject(storages, Formatting.Indented);
        }

        private static Dictionary<string, int> CountThings(SlotGroup group)
        {
            var dict = new Dictionary<string, int>();
            if (group == null) return dict;

            foreach (var thing in group.HeldThings)
            {
                string def = thing.def?.defName;
                if (string.IsNullOrEmpty(def)) continue;
                if (dict.ContainsKey(def)) dict[def] += thing.stackCount;
                else dict[def] = thing.stackCount;
            }
            return dict;
        }

        public string research()
        {
            if (Current.ProgramState != ProgramState.Playing || Current.Game == null)
            {
                var empty = new { currentProject = string.Empty, progress = 0f, finishedProjects = new List<string>() };
                return JsonConvert.SerializeObject(empty, Formatting.Indented);
            }

            var manager = Find.ResearchManager;
            ResearchProjectDef current = null;

            if (manager != null)
            {
                var fld = typeof(ResearchManager).GetField("currentProj", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (fld != null) current = (ResearchProjectDef)fld.GetValue(manager);
            }

            float progress = 0f;
            if (current != null) progress = manager.GetProgress(current) / current.baseCost;

            var data = new
            {
                currentProject = current?.defName ?? string.Empty,
                progress,
                finishedProjects = DefDatabase<ResearchProjectDef>.AllDefsListForReading.Where(p => p.IsFinished).Select(p => p.defName).ToList()
            };
            return JsonConvert.SerializeObject(data, Formatting.Indented);
        }

        public string factions()
        {
            if (Current.ProgramState != ProgramState.Playing || Find.FactionManager == null) return "[]";
            var list = Find.FactionManager.AllFactionsListForReading
                .Select(f => new
                {
                    name = f.Name,
                    def = f.def?.defName,
                    is_player = f.IsPlayer,
                    relation = f.IsPlayer ? string.Empty : (Find.FactionManager?.OfPlayer != null ? Find.FactionManager.OfPlayer.RelationKindWith(f).ToString() : string.Empty),
                    goodwill = f.IsPlayer ? 0 : (Find.FactionManager?.OfPlayer?.GoodwillWith(f) ?? 0),
                }).ToList();
            return JsonConvert.SerializeObject(list, Formatting.Indented);
        }

        public string things()
        {
            var map = Find.CurrentMap;
            var list = new List<object>();
            if (map != null && map.listerThings != null && map.listerThings.AllThings != null)
            {
                list = map.listerThings.AllThings.Select(p => new
                {
                    id = p.thingIDNumber,
                    type = p.GetType().FullName,
                    def = p.def?.defName,
                    position = new { x = p.Position.x, y = p.Position.z },
                    is_forbidden = p.IsForbidden(Faction.OfPlayer),
                }).Cast<object>().ToList();
            }
            return JsonConvert.SerializeObject(list, Formatting.Indented);
        }

        public string buildings()
        {
            var map = Find.CurrentMap;
            var list = new List<object>();
            if (map != null && map.listerThings != null && map.listerThings.AllThings != null)
            {
                list = map.listerThings.AllThings.Where(t => t.def?.building != null).Select(b => new
                {
                    id = b.thingIDNumber,
                    type = b.GetType().FullName,
                    def = b.def?.defName,
                    position = new { x = b.Position.x, y = b.Position.z },
                    is_forbidden = b.IsForbidden(Faction.OfPlayer),
                    faction = b.Faction?.ToString(),
                }).Cast<object>().ToList();
            }
            return JsonConvert.SerializeObject(list, Formatting.Indented);
        }

        public string buildings_filtered(
    string defFilter = null,
    int? x = null, int? y = null, int? radius = null,
    bool playerOnly = true,
    int limit = 200, int offset = 0,
    bool minimal = true)
        {
            var map = Find.CurrentMap;
            IEnumerable<Thing> q = Enumerable.Empty<Thing>();

            if (map != null && map.listerThings != null && map.listerThings.AllThings != null)
            {
                q = map.listerThings.AllThings.Where(t => t.def?.building != null);

                if (!string.IsNullOrWhiteSpace(defFilter))
                {
                    string df = defFilter.Trim();
                    q = q.Where(t => string.Equals(t.def?.defName, df, StringComparison.OrdinalIgnoreCase));
                }

                if (playerOnly)
                {
                    q = q.Where(t => t.Faction == Faction.OfPlayer);
                }

                if (x.HasValue && y.HasValue && radius.HasValue && radius.Value > 0)
                {
                    var center = new IntVec3(x.Value, 0, y.Value);
                    int r2 = radius.Value * radius.Value;
                    q = q.Where(t =>
                    {
                        int dx = t.Position.x - center.x;
                        int dy = t.Position.z - center.z;
                        return dx * dx + dy * dy <= r2;
                    });
                }

                if (offset > 0) q = q.Skip(offset);
                if (limit > 0) q = q.Take(limit);
            }

            if (minimal)
            {
                var listMin = q.Select(b => new
                {
                    id = b.thingIDNumber,
                    def = b.def?.defName,
                    position = new { x = b.Position.x, y = b.Position.z }
                }).ToList();

                return JsonConvert.SerializeObject(listMin, Formatting.Indented);
            }
            else
            {
                var list = q.Select(b => new
                {
                    id = b.thingIDNumber,
                    type = b.GetType().FullName,
                    def = b.def?.defName,
                    position = new { x = b.Position.x, y = b.Position.z },
                    is_forbidden = b.IsForbidden(Faction.OfPlayer),
                    faction = b.Faction?.ToString(),
                }).ToList();

                return JsonConvert.SerializeObject(list, Formatting.Indented);
            }
        }

        public string animals()
        {
            var list = new List<object>();
            var map = Find.CurrentMap;
            if (map != null && map.mapPawns != null && map.mapPawns.AllPawns != null)
            {
                list = map.mapPawns.AllPawns.Where(p => p.RaceProps?.Animal == true)
                    .Select(p => new
                    {
                        id = p.thingIDNumber,
                        name = p.LabelShortCap,
                        def = p.def?.defName,
                        faction = p.Faction?.ToString(),
                        position = new { x = p.Position.x, y = p.Position.z },
                        pregnant = p.health?.hediffSet?.HasHediff(HediffDefOf.Pregnant) ?? false,
                    }).Cast<object>().ToList();
            }

            return JsonConvert.SerializeObject(list, Formatting.Indented);
        }

        public string map()
        {
            Map map = Find.CurrentMap;
            if (map == null) return "{}";
            var info = new
            {
                id = map.Tile,
                size = new { w = map.Size.x, h = map.Size.z },
                biome = map.Biome?.defName,
                tile = map.Tile,
                weather = map.weatherManager?.curWeather?.defName,
                temperature = map.mapTemperature?.OutdoorTemp ?? 0f,
                hour = GenLocalDate.HourOfDay(map),
                season = GenLocalDate.Season(map).ToString(),
                time = Find.TickManager.TicksGame
            };
            return JsonConvert.SerializeObject(info, Formatting.Indented);
        }

        public string zones()
        {
            Map map = Find.CurrentMap;
            var zones = map.zoneManager.AllZones.Select(z => new
            {
                id = z.ID,
                label = z.label,
                type = z.GetType().Name,
                cells = z.Cells?.Select(c => new { x = c.x, y = c.z }).ToList()
            }).ToList();
            return JsonConvert.SerializeObject(zones, Formatting.Indented);
        }

        private static string GetInteractionModeSafe(Pawn_GuestTracker guest)
        {
            if (guest == null) return null;
            try
            {
                var prop = typeof(Pawn_GuestTracker).GetProperty("InteractionMode", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                var val = prop != null ? prop.GetValue(guest, null) : null;
                return val?.ToString();
            }
            catch { return null; }
        }

        public string prisoners()
        {
            var list = new List<object>();
            var map = Find.CurrentMap;
            if (map != null && map.mapPawns != null && map.mapPawns.PrisonersOfColony != null)
            {
                list = map.mapPawns.PrisonersOfColony.Select(p => new
                {
                    id = p.thingIDNumber,
                    label = p.LabelCap,
                    health = p.health?.summaryHealth?.SummaryHealthPercent ?? 1.0f,
                    pos = new { x = p.Position.x, y = p.Position.z },
                    interactionMode = GetInteractionModeSafe(p.guest)
                }).Cast<object>().ToList();
            }
            return JsonConvert.SerializeObject(list, Formatting.Indented);
        }

        public string mods()
        {
            var mods = LoadedModManager.RunningModsListForReading.Select(m => new { name = m.Name, packageId = m.PackageId }).ToList();
            return JsonConvert.SerializeObject(mods, Formatting.Indented);
        }

        public string alerts()
        {
            if (Current.ProgramState != ProgramState.Playing) return "[]";
            try
            {
                var alertsField = typeof(AlertsReadout).GetField("activeAlerts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var active = alertsField?.GetValue(Find.Alerts) as IEnumerable<Alert>;
                var list = (active ?? Enumerable.Empty<Alert>()).Where(a => a.Active).Select(a => (object)new { label = a.Label, priority = a.Priority.ToString() }).ToList();
                return JsonConvert.SerializeObject(list, Formatting.Indented);
            }
            catch
            {
                return "[]";
            }
        }

        public string jobs()
        {
            var colonists = Find.CurrentMap?.mapPawns?.FreeColonists ?? Enumerable.Empty<Pawn>();
            var list = colonists.Select(p => new
            {
                id = p.thingIDNumber,
                name = p.Name.ToStringShort,
                current = p.CurJob?.def?.defName,
                queue = p.jobs?.jobQueue?.Select(q => q.job?.def?.defName).ToList() ?? new List<string>()
            }).ToList();

            return JsonConvert.SerializeObject(list, Formatting.Indented);
        }

        public string GetLetters()
        {
            var list = new List<object>();
            var letters = Find.LetterStack?.LettersListForReading;
            if (letters != null)
            {
                list = letters.Select(l => new
                {
                    def = l.def?.defName,
                    label = l.Label,
                    arrivalTick = l.arrivalTick
                }).Cast<object>().ToList();
            }
            return JsonConvert.SerializeObject(list, Formatting.Indented);
        }

        public string GetAllMapTiles()
        {
            Map map = Find.CurrentMap;
            if (map == null) return "[]";
            int width = map.Size.x;
            int height = map.Size.z;

            var tiles = new List<object>();
            for (int x = 0; x < width; x++)
            {
                for (int y = 0; y < height; y++)
                {
                    IntVec3 cell = new IntVec3(x, 0, y);
                    tiles.Add(new
                    {
                        x,
                        y,
                        terrain = map.terrainGrid?.TerrainAt(cell)?.defName,
                        roof = map.roofGrid?.RoofAt(cell)?.defName,
                        zone = map.zoneManager?.ZoneAt(cell)?.label,
                        things = map.thingGrid?.ThingsListAt(cell)?.Select(t => t.def?.defName).ToList() ?? new List<string>()
                    });
                }
            }

            return JsonConvert.SerializeObject(tiles, Formatting.Indented);
        }

        public string GetMapTile(int x, int y)
        {
            Map map = Find.CurrentMap;
            if (map == null) return "{}";
            if (x < 0 || y < 0 || x >= map.Size.x || y >= map.Size.z)
            {
                return JsonConvert.SerializeObject(new { error = "Coordinates out of bounds." }, Formatting.Indented);
            }

            IntVec3 cell = new IntVec3(x, 0, y);
            var info = new
            {
                x,
                y,
                terrain = map.terrainGrid?.TerrainAt(cell)?.defName,
                roof = map.roofGrid?.RoofAt(cell)?.defName,
                zone = map.zoneManager?.ZoneAt(cell)?.label,
                things = map.thingGrid?.ThingsListAt(cell)?.Select(t => t.def?.defName).ToList() ?? new List<string>()
            };

            return JsonConvert.SerializeObject(info, Formatting.Indented);
        }

        // ---------- Action endpoints (called by routes) ----------
        public void input_command(int id, string label, int target_id)
        {
            Pawn p = get_pawn(id);
            Thing target_p = null;
            if (target_id != 0) target_p = get_thing(target_id);

            foreach (Gizmo g in p.GetGizmos())
            {
                if ((g as Command)?.Label != label && g.GetType().FullName != label) continue;

                if (g is Command_Toggle g1) { g1.toggleAction(); return; }
                if (g is Command_Action g2) { g2.action(); return; }
                if (g is Command_VerbTarget g3) { g3.verb.TryStartCastOn(target_p); return; }
            }
            throw new Exception("command not found.");
        }

        public void input_add_designation(int id, string type)
        {
            Thing target = get_thing(id);
            Designator dr = null;
            if (type == "Designator_Hunt") dr = new Designator_Hunt();
            else if (type == "Designator_Slaughter") dr = new Designator_Slaughter();

            if (dr == null) throw new Exception("unknown designator: " + type);
            if (!dr.CanDesignateThing(target)) throw new Exception("can not designate.");
            dr.DesignateThing(target);
        }

        public void input_remove_all_designation(int id)
        {
            Thing target = get_thing(id);
            Find.CurrentMap.designationManager.RemoveAllDesignationsOn(target);
        }

        public void input_set_forbidden(int id, bool value)
        {
            get_thing(id).SetForbidden(value);
        }

        public void input_blueprint(int x, int y, string thing, string stuff, int rotation)
        {
            ThingDef thingToBuild = DefDatabase<ThingDef>.GetNamed(thing);
            ThingDef stuffToUse = null;
            if (!string.IsNullOrEmpty(stuff)) stuffToUse = DefDatabase<ThingDef>.GetNamed(stuff);
            IntVec3 desiredPosition = new IntVec3(x, 0, y);
            Rot4 rot = new Rot4(rotation);
            if (!GenConstruct.CanPlaceBlueprintAt(thingToBuild, desiredPosition, rot, Find.CurrentMap, stuffDef: stuffToUse).Accepted)
            {
                throw new Exception("cannot place blueprint.");
            }
            GenConstruct.PlaceBlueprintForBuild(thingToBuild, desiredPosition, Find.CurrentMap, rot, Faction.OfPlayer, stuffToUse);
        }

        public void input_surgery(int id, string recipe, string body_part)
        {
            Pawn p = get_pawn(id);
            RecipeDef r = DefDatabase<RecipeDef>.GetNamed(recipe);

            BodyPartRecord bodyPart = null;
            if (!string.IsNullOrEmpty(body_part))
                bodyPart = p.health.hediffSet.GetNotMissingParts().FirstOrDefault(part => part.Label == body_part || part.def?.defName == body_part);

            Bill_Medical newBill = new Bill_Medical(r, null);
            newBill.Part = bodyPart;
            p.health.surgeryBills.AddBill(newBill);
        }

        public string input_create_zone(string label, int x, int y)
        {
            Map map = Find.CurrentMap;
            Zone_Stockpile zone = new Zone_Stockpile(0, map.zoneManager);
            zone.label = label;
            zone.AddCell(new IntVec3(x, 0, y));
            map.zoneManager.RegisterZone(zone);
            return "\"" + zone.ID + "\"";
        }

        public void input_zone_add_cell(int zone_id, int x, int y)
        {
            Map map = Find.CurrentMap;
            Zone zone = map.zoneManager.AllZones.FirstOrDefault(z => z.ID == zone_id);
            if (zone == null)
                throw new Exception("zone not found.");
            zone.AddCell(new IntVec3(x, 0, y));
        }

        public object input_add_bill(int buildingId, string recipe, string repeatMode = "RepeatCount", int count = 1, bool suspended = false)
        {
            Thing thing = get_thing(buildingId);

            var giver = thing as IBillGiver;
            if (giver == null || giver.BillStack == null)
                throw new Exception("target is not a bill giver (production table).");

            var r = DefDatabase<RecipeDef>.GetNamedSilentFail(recipe);
            if (r == null) throw new Exception("unknown recipe: " + recipe);

            if (r.recipeUsers != null && !r.recipeUsers.Contains(thing.def))
                throw new Exception($"recipe {recipe} not allowed on {thing.def?.defName}");

            var bill = new Bill_Production(r);

            switch ((repeatMode ?? "RepeatCount").Trim())
            {
                case "RepeatCount":
                    bill.repeatMode = BillRepeatModeDefOf.RepeatCount;
                    bill.repeatCount = Math.Max(1, count);
                    break;
                case "TargetCount":
                    bill.repeatMode = BillRepeatModeDefOf.TargetCount;
                    bill.targetCount = Math.Max(1, count);
                    break;
                case "Forever":
                    bill.repeatMode = BillRepeatModeDefOf.Forever;
                    break;
                default:
                    throw new Exception("unknown repeatMode (use RepeatCount | TargetCount | Forever)");
            }

            bill.suspended = suspended;

            giver.BillStack.AddBill(bill);

            int index = giver.BillStack.IndexOf(bill);
            return new
            {
                buildingId,
                recipe = r.defName,
                repeatMode = bill.repeatMode?.defName,
                count = (bill.repeatMode == BillRepeatModeDefOf.RepeatCount) ? bill.repeatCount
                      : (bill.repeatMode == BillRepeatModeDefOf.TargetCount) ? bill.targetCount
                      : 0,
                suspended = bill.suspended,
                index
            };
        }
        public string list_bills(int buildingId)
        {
            Thing thing = get_thing(buildingId);
            var giver = thing as IBillGiver;
            if (giver == null || giver.BillStack == null)
                return "[]";

            var list = giver.BillStack.Bills.Select((b, i) =>
            {
                var prod = b as Bill_Production;
                return new
                {
                    index = i,
                    recipe = b?.recipe?.defName,
                    repeatMode = prod?.repeatMode?.defName,
                    repeatCount = prod?.repeatCount ?? 0,
                    targetCount = prod?.targetCount ?? 0,
                    suspended = b?.suspended ?? false
                };
            }).ToList();

            return JsonConvert.SerializeObject(list, Formatting.Indented);
        }

        public string input_prioritize(int pawnId, int targetId, string workType = null)
        {
            Pawn pawn = get_pawn(pawnId);
            Thing target = get_thing(targetId);
            if (pawn.Map != target.Map) throw new Exception("pawn and target must be on the same map.");

            if (pawn.drafter != null && pawn.drafter.Drafted) pawn.drafter.Drafted = false;

            WorkTypeDef workTypeDef = null;
            if (!string.IsNullOrEmpty(workType))
            {
                workTypeDef = DefDatabase<WorkTypeDef>.GetNamedSilentFail(workType);
                if (workTypeDef == null) throw new Exception("unknown WorkTypeDef: " + workType);
            }

            bool isHunting = workTypeDef != null && workTypeDef.defName == "Hunting";
            if (isHunting)
            {
                var tPawn = target as Pawn;
                if (tPawn != null && tPawn.RaceProps?.Animal == true)
                {
                    var des = Find.CurrentMap.designationManager.DesignationOn(target, DesignationDefOf.Hunt);
                    if (des == null)
                    {
                        try { input_add_designation(targetId, "Designator_Hunt"); } catch { /* on tente quand même ensuite */ }
                    }
                }

                if (pawn.playerSettings?.AreaRestrictionInPawnCurrentMap != null)
                    pawn.playerSettings.AreaRestrictionInPawnCurrentMap = null;

                bool hasRanged =
                    pawn.equipment?.Primary != null &&
                    pawn.equipment.PrimaryEq != null &&
                    pawn.equipment.PrimaryEq.PrimaryVerb != null &&
                    pawn.equipment.PrimaryEq.PrimaryVerb.IsMeleeAttack == false;
                if (!hasRanged)
                    throw new Exception("hunter requires a ranged weapon to hunt.");
            }

            if (!pawn.CanReach(target, PathEndMode.Touch, Danger.Deadly, false, false, TraverseMode.ByPawn))
                throw new Exception("target not reachable (area/doors/obstacles).");
            if (!pawn.CanReserve(target))
                throw new Exception("target is reserved by another pawn.");

            var workGivers = DefDatabase<WorkGiverDef>.AllDefsListForReading;
            if (workTypeDef != null) workGivers = workGivers.Where(wg => wg.workType == workTypeDef).ToList();

            Job foundJob = null;
            string pickedWorkGiver = null;

            foreach (var wg in workGivers)
            {
                try
                {
                    var scanner = wg.Worker as WorkGiver_Scanner;
                    if (scanner == null) continue;

                    if (scanner.PotentialWorkThingRequest.Accepts(target))
                    {
                        if (scanner.HasJobOnThing(pawn, target, true))
                        {
                            foundJob = scanner.JobOnThing(pawn, target, true);
                            pickedWorkGiver = wg.defName;
                            if (foundJob != null) break;
                        }
                    }
                }
                catch { /* skip */ }
            }

            if (foundJob == null)
            {
                foreach (var wg in workGivers)
                {
                    try
                    {
                        var scanner = wg.Worker as WorkGiver_Scanner;
                        if (scanner == null) continue;

                        var cell = target.Position;
                        if (scanner.HasJobOnCell(pawn, cell, true))
                        {
                            foundJob = scanner.JobOnCell(pawn, cell, true);
                            pickedWorkGiver = wg.defName;
                            if (foundJob != null) break;
                        }
                    }
                    catch { /* skip */ }
                }
            }

            if (foundJob == null && isHunting)
            {
                try
                {
                    var job = JobMaker.MakeJob(JobDefOf.Hunt, target);
                    if (job != null)
                    {
                        job.playerForced = true;
                        if (pawn.jobs.TryTakeOrderedJob(job, JobTag.MiscWork))
                            return job.def?.defName ?? "Hunt";
                    }
                }
                catch
                {
                    // error
                }
            }

            if (foundJob == null)
            {
                var more = isHunting ? " (check hunt designation, ranged weapon, reachability, reservation, mod constraints)" : "";
                throw new Exception("no prioritizable job found on target for this pawn." + more);
            }

            foundJob.playerForced = true;
            bool ok = pawn.jobs.TryTakeOrderedJob(foundJob, JobTag.MiscWork);
            if (!ok) throw new Exception("failed to start job: " + (foundJob.def?.defName ?? "unknown"));

            return foundJob.def?.defName ?? pickedWorkGiver ?? "JobStarted";
        }
    }

    class Server
    {
        private static HttpListener _listener;
        private static int Port => ARROM_Mod.Settings?.serverPort ?? 8765;
        private static readonly string Prefix = $"http://+:{Port}/";
        private static Thread _thread;
        private static readonly ApiHandler _apiHandler;

        // Cached JSON responses refreshed on game load
        private static string _cacheColonyInfo = "{}";
        private static string _cacheLetters = "[]";
        private static string _cacheColonists = "[]";
        private static readonly Dictionary<int, string> _cacheColonistsById = new Dictionary<int, string>();
        private static readonly object _cacheLock = new object();

        static Server()
        {
            _apiHandler = new ApiHandler();
        }

        public static void Start()
        {
            if (_listener != null) return;

            _listener = new HttpListener();
            _listener.Prefixes.Add(Prefix);
            _listener.Start();

            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();
        }

        public static void Stop()
        {
            _listener?.Close();
            _listener = null;
            _thread = null;
        }

        public static void RefreshCache()
        {
            try
            {
                lock (_cacheLock)
                {
                    _cacheColonyInfo = GetColonyInfo();
                    _cacheLetters = _apiHandler.GetLetters();

                    Map map = Find.CurrentMap;
                    var colonists = new List<object>();
                    if (map != null && map.mapPawns != null && map.mapPawns.FreeColonists != null)
                    {
                        colonists = map.mapPawns.FreeColonists.Select(p => new
                        {
                            id = p.thingIDNumber,
                            label = p.LabelCap,
                            drafted = p.Drafted,
                            health = new
                            {
                                hp = p.health?.summaryHealth?.SummaryHealthPercent ?? 1.0f,
                                bleeding = p.health?.hediffSet?.BleedRateTotal ?? 0f
                            },
                            mental = new
                            {
                                active = p.InMentalState,
                                def = p.MentalState?.def?.defName,
                                label = p.MentalState?.def?.label?.ToString()
                            },
                            pos = new { x = p.Position.x, y = p.Position.z }
                        }).Cast<object>().ToList();
                    }

                    _cacheColonists = JsonConvert.SerializeObject(colonists, Formatting.Indented);

                    _cacheColonistsById.Clear();
                    foreach (var p in map?.mapPawns?.FreeColonists ?? new List<Pawn>())
                    {
                        string detail = GetColonistById(p.thingIDNumber);
                        _cacheColonistsById[p.thingIDNumber] = detail;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error($"[ARROM] RefreshCache failed: {ex}");
            }
        }

        private static void Loop()
        {
            while (_listener != null && _listener.IsListening)
            {
                try
                {
                    var ctx = _listener.GetContext();
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try { Handle(ctx); }
                        catch (Exception ex) { Log.Error($"[ARROM] Handle error: {ex}"); }
                    });
                }
                catch (HttpListenerException)
                {
                    // listener stopped
                }
                catch (Exception ex)
                {
                    Log.Error($"[ARROM] HttpListener error: {ex}");
                }
            }
        }

        // ---------- Response envelope ----------
        private class Envelope
        {
            public bool success { get; set; }
            public object data { get; set; }
            public string error { get; set; }
        }

        private static void WriteEnvelope(HttpListenerContext ctx, int statusCode, bool success, object data, string error)
        {
            var env = new Envelope { success = success, data = data, error = error };
            string payload = JsonConvert.SerializeObject(env, new JsonSerializerSettings { Formatting = Formatting.Indented });
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            ctx.Response.StatusCode = statusCode;
            ctx.Response.ContentType = "application/json";
            ctx.Response.ContentEncoding = Encoding.UTF8;
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
        }

        private static T DeserializeBody<T>(HttpListenerRequest req)
        {
            using (var sr = new System.IO.StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
            {
                var txt = sr.ReadToEnd();
                if (string.IsNullOrWhiteSpace(txt)) return default(T);
                return JsonConvert.DeserializeObject<T>(txt);
            }
        }

        private static T OnMainThread<T>(Func<T> f) { 
            T result = default; 
            ARROM_GameComponent.InvokeOnMainThread(() => { result = f(); }); 
            return result; 
        }

        private static object ParseJsonOrReturnString(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try { return JsonConvert.DeserializeObject<object>(json); }
            catch { return json; }
        }

        // ---------- Router ----------
        private static void Handle(HttpListenerContext ctx)
        {
            // Auth
            var key = ctx.Request.Headers["X-ARROM-Key"];
            var expected = ARROM_Mod.Settings?.apiKey ?? "change-me";
            if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(key) || key != expected)
            {
                WriteEnvelope(ctx, 401, false, null, "Unauthorized");
                return;
            }

            Monitor.Enter(ApiHandler.TickSyncLock);
            try
            {
                var method = ctx.Request.HttpMethod?.ToUpperInvariant() ?? "GET";
                var path = ctx.Request.Url?.AbsolutePath?.Trim('/') ?? "";
                var segments = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);

                if (segments.Length == 0)
                {
                    WriteEnvelope(ctx, 200, true, new { name = "ARROM", status = "ok" }, null);
                    return;
                }

                switch (segments[0])
                {
                    // ----- Colonists -----
                    case "colonists":
                        {
                            if (segments.Length == 1 && method == "GET")
                            {
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(_cacheColonists), null);
                                return;
                            }
                            if (segments.Length >= 2)
                            {
                                if (!int.TryParse(segments[1], out int cid))
                                {
                                    WriteEnvelope(ctx, 400, false, null, "Invalid colonist id");
                                    return;
                                }
                                if (segments.Length == 2 && method == "GET")
                                {
                                    if (_cacheColonistsById.TryGetValue(cid, out var jsonById))
                                        WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(jsonById), null);
                                    else
                                        WriteEnvelope(ctx, 404, false, null, "Colonist not found");
                                    return;
                                }
                                if (segments.Length >= 3 && method == "POST")
                                {
                                    var action = segments[2];
                                    try
                                    {
                                        if (action == "draft" || action == "undraft")
                                        {
                                            ARROM_GameComponent.InvokeOnMainThread(() => _apiHandler.input_command(cid, "Mobiliser", 0)); // toggle
                                            WriteEnvelope(ctx, 200, true, new { draftedToggled = true }, null);
                                            return;
                                        }
                                        if (action == "attack")
                                        {
                                            var body = DeserializeBody<Dictionary<string, int>>(ctx.Request) ?? new Dictionary<string, int>();
                                            body.TryGetValue("targetId", out int targetId);
                                            if (targetId == 0)
                                            {
                                                WriteEnvelope(ctx, 400, false, null, "Missing targetId");
                                                return;
                                            }
                                            ARROM_GameComponent.InvokeOnMainThread(() => _apiHandler.input_command(cid, "Command_VerbTarget", targetId));
                                            WriteEnvelope(ctx, 200, true, new { attacked = true, targetId }, null);
                                            return;
                                        }
                                        if (action == "surgery")
                                        {
                                            var body = DeserializeBody<Dictionary<string, string>>(ctx.Request) ?? new Dictionary<string, string>();
                                            body.TryGetValue("recipe", out string recipe);
                                            body.TryGetValue("bodyPart", out string bodyPart);
                                            if (string.IsNullOrEmpty(recipe))
                                            {
                                                WriteEnvelope(ctx, 400, false, null, "Missing recipe");
                                                return;
                                            }
                                            ARROM_GameComponent.InvokeOnMainThread(() => _apiHandler.input_surgery(cid, recipe, bodyPart));
                                            WriteEnvelope(ctx, 200, true, new { surgeryAdded = true }, null);
                                            return;
                                        }
                                        if (action == "prioritize")
                                        {
                                            var body = DeserializeBody<Dictionary<string, object>>(ctx.Request) ?? new Dictionary<string, object>();
                                            if (!body.ContainsKey("targetId"))
                                            {
                                                WriteEnvelope(ctx, 400, false, null, "Missing targetId");
                                                return;
                                            }

                                            int targetId = Convert.ToInt32(body["targetId"]);
                                            string workType = null;
                                            if (body.ContainsKey("workType") && body["workType"] != null)
                                                workType = body["workType"].ToString();

                                            try
                                            {
                                                string jobDef = null;
                                                ARROM_GameComponent.InvokeOnMainThread(() =>
                                                {
                                                    jobDef = _apiHandler.input_prioritize(cid, targetId, workType);
                                                });
                                                WriteEnvelope(ctx, 200, true, new { prioritized = true, targetId, job = jobDef, workType }, null);
                                                return;
                                            }
                                            catch (Exception ex)
                                            {
                                                WriteEnvelope(ctx, 500, false, null, ex.Message);
                                                return;
                                            }
                                        }

                                    }
                                    catch (Exception ex)
                                    {
                                        WriteEnvelope(ctx, 500, false, null, ex.Message);
                                        return;
                                    }
                                }
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method or route not allowed for /colonists");
                            return;
                        }

                    // ----- Animals -----
                    case "animals":
                        {
                            if (segments.Length == 1 && method == "GET")
                            {
                                var json = OnMainThread(() => _apiHandler.animals());
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(json), null);
                                return;
                            }
                            if (segments.Length >= 3 && method == "POST")
                            {
                                if (!int.TryParse(segments[1], out int aid))
                                {
                                    WriteEnvelope(ctx, 400, false, null, "Invalid animal id");
                                    return;
                                }
                                var action = segments[2];
                                try
                                {
                                    if (action == "hunt")
                                    {
                                        ARROM_GameComponent.InvokeOnMainThread(() => _apiHandler.input_add_designation(aid, "Designator_Hunt"));
                                        WriteEnvelope(ctx, 200, true, new { designated = "hunt" }, null);
                                        return;
                                    }
                                    if (action == "slaughter")
                                    {
                                        ARROM_GameComponent.InvokeOnMainThread(() => _apiHandler.input_add_designation(aid, "Designator_Slaughter"));
                                        WriteEnvelope(ctx, 200, true, new { designated = "slaughter" }, null);
                                        return;
                                    }
                                }
                                catch (Exception ex)
                                {
                                    WriteEnvelope(ctx, 500, false, null, ex.Message);
                                    return;
                                }
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method or route not allowed for /animals");
                            return;
                        }

                    // ----- Things -----
                    case "things":
                        {
                            if (segments.Length == 1 && method == "GET")
                            {
                                var json = OnMainThread(() => _apiHandler.things());
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(json), null);
                                return;
                            }
                            if (segments.Length >= 3 && method == "PUT" && segments[2] == "forbidden")
                            {
                                if (!int.TryParse(segments[1], out int tid))
                                {
                                    WriteEnvelope(ctx, 400, false, null, "Invalid thing id");
                                    return;
                                }
                                var body = DeserializeBody<Dictionary<string, bool>>(ctx.Request) ?? new Dictionary<string, bool>();
                                bool value = body.ContainsKey("value") && body["value"];
                                try
                                {
                                    ARROM_GameComponent.InvokeOnMainThread(() => _apiHandler.input_set_forbidden(tid, value));
                                    WriteEnvelope(ctx, 200, true, new { id = tid, forbidden = value }, null);
                                }
                                catch (Exception ex)
                                {
                                    WriteEnvelope(ctx, 500, false, null, ex.Message);
                                }
                                return;
                            }
                            if (segments.Length >= 3 && method == "DELETE" && segments[2] == "designations")
                            {
                                if (!int.TryParse(segments[1], out int tid))
                                {
                                    WriteEnvelope(ctx, 400, false, null, "Invalid thing id");
                                    return;
                                }
                                try
                                {
                                    ARROM_GameComponent.InvokeOnMainThread(() => _apiHandler.input_remove_all_designation(tid));
                                    WriteEnvelope(ctx, 200, true, new { id = tid, designationsCleared = true }, null);
                                }
                                catch (Exception ex)
                                {
                                    WriteEnvelope(ctx, 500, false, null, ex.Message);
                                }
                                return;
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method or route not allowed for /things");
                            return;
                        }

                    // ----- Blueprints -----
                    case "blueprints":
                        {
                            if (method == "POST")
                            {
                                var body = DeserializeBody<Dictionary<string, object>>(ctx.Request) ?? new Dictionary<string, object>();
                                if (!body.ContainsKey("x") || !body.ContainsKey("y") || !body.ContainsKey("thing"))
                                {
                                    WriteEnvelope(ctx, 400, false, null, "Body must include x, y, thing");
                                    return;
                                }
                                int x = Convert.ToInt32(body["x"]);
                                int y = Convert.ToInt32(body["y"]);
                                string def = body["thing"]?.ToString();
                                string stuff = body.ContainsKey("stuff") ? body["stuff"]?.ToString() : null;
                                int rot = body.ContainsKey("rotation") ? Convert.ToInt32(body["rotation"]) : 0;
                                try
                                {
                                    ARROM_GameComponent.InvokeOnMainThread(() => _apiHandler.input_blueprint(x, y, def, stuff, rot));
                                    WriteEnvelope(ctx, 201, true, new { blueprintPlaced = true, x, y, def, stuff, rotation = rot }, null);
                                }
                                catch (Exception ex)
                                {
                                    WriteEnvelope(ctx, 500, false, null, ex.Message);
                                }
                                return;
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method not allowed for /blueprints");
                            return;
                        }

                    // ----- Time control -----
                    case "time":
                        {
                            if (segments.Length == 1 && method == "GET")
                            {
                                var state = OnMainThread(() => GetTimeState());
                                WriteEnvelope(ctx, 200, true, state, null);
                                return;
                            }

                            if (segments.Length == 1 && method == "PUT")
                            {
                                try
                                {
                                    var body = DeserializeBody<Dictionary<string, string>>(ctx.Request) ?? new Dictionary<string, string>();
                                    if (!body.TryGetValue("speed", out var sp) || string.IsNullOrWhiteSpace(sp))
                                    {
                                        WriteEnvelope(ctx, 400, false, null, "Body must include speed");
                                        return;
                                    }

                                    ARROM_GameComponent.InvokeOnMainThread(() =>
                                    {
                                        Find.TickManager.CurTimeSpeed = ParseTimeSpeed(sp);
                                    });

                                    var state = OnMainThread(() => GetTimeState());
                                    WriteEnvelope(ctx, 200, true, state, null);
                                    return;
                                }
                                catch (Exception ex)
                                {
                                    WriteEnvelope(ctx, 500, false, null, ex.Message);
                                    return;
                                }
                            }

                            if (segments.Length == 2 && method == "POST")
                            {
                                var action = segments[1];
                                try
                                {
                                    if (action == "pause")
                                    {
                                        ARROM_GameComponent.InvokeOnMainThread(() => { Find.TickManager.CurTimeSpeed = TimeSpeed.Paused; });
                                        var state = OnMainThread(() => GetTimeState());
                                        WriteEnvelope(ctx, 200, true, state, null);
                                        return;
                                    }
                                    if (action == "resume")
                                    {
                                        ARROM_GameComponent.InvokeOnMainThread(() =>
                                        {
                                            // Reprend au moins en Normal si on était en pause
                                            if (Find.TickManager.CurTimeSpeed == TimeSpeed.Paused)
                                                Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                                        });
                                        var state = OnMainThread(() => GetTimeState());
                                        WriteEnvelope(ctx, 200, true, state, null);
                                        return;
                                    }
                                }
                                catch (Exception ex)
                                {
                                    WriteEnvelope(ctx, 500, false, null, ex.Message);
                                    return;
                                }
                            }

                            WriteEnvelope(ctx, 405, false, null, "Method or route not allowed for /time");
                            return;
                        }

                    // ----- Map -----
                    case "map":
                        {
                            if (segments.Length == 1 && method == "GET")
                            {
                                var json = OnMainThread(() => _apiHandler.map());
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(json), null);
                                return;
                            }
                            if (segments.Length >= 2 && segments[1] == "tiles")
                            {
                                if (segments.Length == 2 && method == "GET")
                                {
                                    WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(OnMainThread(() => _apiHandler.GetAllMapTiles())), null);
                                    return;
                                }
                                if (segments.Length >= 4 && method == "GET"
                                    && int.TryParse(segments[2], out int tx)
                                    && int.TryParse(segments[3], out int ty))
                                {
                                    WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(OnMainThread(() => _apiHandler.GetMapTile(tx, ty))), null);
                                    return;
                                }
                                WriteEnvelope(ctx, 400, false, null, "Invalid /map/tiles route");
                                return;
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method or route not allowed for /map");
                            return;
                        }

                    // ----- Zones -----
                    case "zones":
                        {
                            if (segments.Length == 1 && method == "GET")
                            {
                                var json = OnMainThread(() => _apiHandler.zones());
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(json), null);
                                return;
                            }
                            if (segments.Length == 1 && method == "POST")
                            {
                                string label = null; int x = 0, y = 0;
                                try
                                {
                                    var jo = DeserializeBody<Newtonsoft.Json.Linq.JObject>(ctx.Request);
                                    label = (string)jo?["label"];
                                    x = (int?)jo?["x"] ?? 0;
                                    y = (int?)jo?["y"] ?? 0;
                                }
                                catch { }
                                if (string.IsNullOrWhiteSpace(label) || (x == 0 && y == 0))
                                {
                                    WriteEnvelope(ctx, 400, false, null, "Body must include label (string), x (int), y (int)");
                                    return;
                                }
                                try
                                {
                                    string zidJson = null; ARROM_GameComponent.InvokeOnMainThread(() => { zidJson = _apiHandler.input_create_zone(label, x, y); });
                                    var zid = JsonConvert.DeserializeObject<string>(zidJson);
                                    WriteEnvelope(ctx, 201, true, new { id = zid, label, x, y }, null);
                                    return;
                                }
                                catch (Exception ex)
                                {
                                    WriteEnvelope(ctx, 500, false, null, ex.Message);
                                    return;
                                }
                            }
                            if (segments.Length == 3 && method == "PUT" && segments[2] == "cells")
                            {
                                if (!int.TryParse(segments[1], out int zid))
                                {
                                    WriteEnvelope(ctx, 400, false, null, "Invalid zone id");
                                    return;
                                }
                                int x = 0, y = 0;
                                try
                                {
                                    var jo = DeserializeBody<Newtonsoft.Json.Linq.JObject>(ctx.Request);
                                    x = (int?)jo?["x"] ?? 0;
                                    y = (int?)jo?["y"] ?? 0;
                                }
                                catch { }
                                if (x == 0 && y == 0)
                                {
                                    WriteEnvelope(ctx, 400, false, null, "Body must include x (int) and y (int)");
                                    return;
                                }
                                try
                                {
                                    ARROM_GameComponent.InvokeOnMainThread(() => _apiHandler.input_zone_add_cell(zid, x, y));
                                    WriteEnvelope(ctx, 200, true, new { id = zid, x, y, added = true }, null);
                                    return;
                                }
                                catch (Exception ex)
                                {
                                    WriteEnvelope(ctx, 500, false, null, ex.Message);
                                    return;
                                }
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method or route not allowed for /zones");
                            return;
                        }

                    // ----- Colony / Letters -----
                    case "colony":
                        {
                            if (method == "GET")
                            {
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(_cacheColonyInfo), null);
                                return;
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method not allowed for /colony");
                            return;
                        }
                    case "letters":
                        {
                            if (method == "GET")
                            {
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(_cacheLetters), null);
                                return;
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method not allowed for /letters");
                            return;
                        }

                    // ----- Misc listing -----
                    case "buildings":
                        {
                            // ---- /buildings/{id}/bills ----
                            if (segments.Length >= 3 && int.TryParse(segments[1], out int bid) && segments[2] == "bills")
                            {
                                try
                                {
                                    if (method == "GET")
                                    {
                                        var json = _apiHandler.list_bills(bid);
                                        WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(json), null);
                                        return;
                                    }
                                    if (method == "POST")
                                    {
                                        var body = DeserializeBody<Dictionary<string, object>>(ctx.Request) ?? new Dictionary<string, object>();
                                        if (!body.ContainsKey("recipe") || body["recipe"] == null)
                                        {
                                            WriteEnvelope(ctx, 400, false, null, "Body must include recipe (string)");
                                            return;
                                        }

                                        string recipe = body["recipe"].ToString();
                                        string repeatMode = body.ContainsKey("repeatMode") && body["repeatMode"] != null ? body["repeatMode"].ToString() : "RepeatCount";
                                        int count = body.ContainsKey("count") ? Convert.ToInt32(body["count"]) : 1;
                                        bool suspended = body.ContainsKey("suspended") && body["suspended"] != null && bool.TryParse(body["suspended"].ToString(), out var s) ? s : false;

                                        object result = null;
                                        ARROM_GameComponent.InvokeOnMainThread(() =>
                                        {
                                            result = _apiHandler.input_add_bill(bid, recipe, repeatMode, count, suspended);
                                        });
                                        WriteEnvelope(ctx, 201, true, result, null);
                                        return;
                                    }

                                    WriteEnvelope(ctx, 405, false, null, "Method not allowed for /buildings/{id}/bills");
                                    return;
                                }
                                catch (Exception ex)
                                {
                                    WriteEnvelope(ctx, 500, false, null, ex.Message);
                                    return;
                                }
                            }

                            // ---- /buildings (filtrable + paginable) ----
                            if (method == "GET")
                            {
                                // Query params: ?def=DefName&x=..&y=..&radius=..&player=false&limit=200&offset=0&fields=min|full
                                var q = ctx.Request.QueryString;

                                string defFilter = q["def"];

                                int? qx = int.TryParse(q["x"], out var _qx) ? (int?)_qx : null;
                                int? qy = int.TryParse(q["y"], out var _qy) ? (int?)_qy : null;
                                int? radius = int.TryParse(q["radius"], out var _r) ? (int?)_r : null;

                                bool playerOnly = true;
                                if (!string.IsNullOrEmpty(q["player"])) bool.TryParse(q["player"], out playerOnly);

                                int limit = 200;
                                if (int.TryParse(q["limit"], out var _lim)) limit = _lim;

                                int offset = 0;
                                if (int.TryParse(q["offset"], out var _off)) offset = _off;

                                string fields = q["fields"];
                                bool minimal = !string.Equals(fields, "full", StringComparison.OrdinalIgnoreCase);

                                var json = OnMainThread(() => _apiHandler.buildings_filtered(defFilter, qx, qy, radius, playerOnly, limit, offset, minimal));
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(json), null);
                                return;
                            }

                            WriteEnvelope(ctx, 405, false, null, "Method not allowed for /buildings");
                            return;
                        }
                    case "factions":
                        {
                            if (method == "GET")
                            {
                                var json = OnMainThread(() => _apiHandler.factions());
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(json), null);
                                return;
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method not allowed for /factions");
                            return;
                        }
                    case "research":
                        {
                            if (method == "GET")
                            {
                                var json = OnMainThread(() => _apiHandler.research());
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(json), null);
                                return;
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method not allowed for /research");
                            return;
                        }
                    case "storage":
                        {
                            if (segments.Length == 1 && method == "GET")
                            {
                                var json = OnMainThread(() => _apiHandler.storage());
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(json), null);
                                return;
                            }
                            if (segments.Length >= 2 && segments[1] == "detail" && method == "GET")
                            {
                                var json = OnMainThread(() => _apiHandler.storage_detail());
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(json), null);
                                return;
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method not allowed for /storage");
                            return;
                        }
                    case "mods":
                        {
                            if (method == "GET")
                            {
                                var json = _apiHandler.mods();
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(json), null);
                                return;
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method not allowed for /mods");
                            return;
                        }
                    case "alerts":
                        {
                            if (method == "GET")
                            {
                                var json = OnMainThread(() => _apiHandler.alerts());
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(json), null);
                                return;
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method not allowed for /alerts");
                            return;
                        }
                    case "jobs":
                        {
                            if (method == "GET")
                            {
                                var json = OnMainThread(() => _apiHandler.jobs());
                                WriteEnvelope(ctx, 200, true, ParseJsonOrReturnString(json), null);
                                return;
                            }
                            WriteEnvelope(ctx, 405, false, null, "Method not allowed for /jobs");
                            return;
                        }
                }

                WriteEnvelope(ctx, 404, false, null, "Route not found");
            }
            catch (Exception ex)
            {
                WriteEnvelope(ctx, 500, false, null, ex.Message);
            }
            finally
            {
                Monitor.Exit(ApiHandler.TickSyncLock);
                ctx.Response.OutputStream.Close();
            }
        }

        // ---------- Helpers for cache ----------
        private static List<object> GetPawnCommands(Pawn p)
        {
            var list = new List<object>();
            try
            {
                foreach (var g in p.GetGizmos())
                {
                    var cmd = g as Command;
                    if (cmd == null) continue;

                    // On expose le type complet (utile si le label n’est pas stable)
                    // et le label visible en jeu.
                    list.Add(new
                    {
                        type = g.GetType().FullName,
                        label = cmd.Label // peut être null pour certains mods, c’est OK
                    });
                }
            }
            catch
            {
                // En cas de mod exotique qui jette, on ignore proprement
            }
            return list;
        }

        private static string GetColonyInfo()
        {
            Map map = Find.CurrentMap;
            var info = new
            {
                colonyName = map?.info?.parent?.LabelCap ?? "Unnamed",
                colonistCount = map?.mapPawns?.FreeColonistsCount ?? 0,
                wealth = map?.wealthWatcher?.WealthTotal ?? 0
            };

            return JsonConvert.SerializeObject(info, Formatting.Indented);
        }

        private static string GetColonistById(int pawnId)
        {
            Map map = Find.CurrentMap;
            Pawn p = map?.mapPawns?.AllPawnsSpawned?.FirstOrDefault(_p => _p.thingIDNumber == pawnId);
            if (p == null) return "{}";

            var detail = new
            {
                id = p.thingIDNumber,
                label = p.LabelCap,
                age = p.ageTracker?.AgeBiologicalYears ?? 0,
                race = p.def?.defName,
                gender = p.gender.ToString(),
                health = new
                {
                    hp = p.health?.summaryHealth?.SummaryHealthPercent ?? 1.0f,
                    bleeding = p.health?.hediffSet?.BleedRateTotal ?? 0f
                },
                mental = new
                {
                    active = p.InMentalState,
                    def = p.MentalState?.def?.defName,
                    label = p.MentalState?.def?.label?.ToString()
                },
                mood = p.needs?.mood?.CurLevelPercentage ?? 0f,
                drafted = p.Drafted,
                pos = new { x = p.Position.x, y = p.Position.z },
                hediffs = p.health?.hediffSet?.hediffs?.Select(h => new { def = h.def?.defName, sev = h.Severity, visible = h.Visible }).ToList(),
                skills = p.skills?.skills?.Select(s => new { skill = s.def?.defName, level = s.Level, passion = s.passion.ToString() }).ToList(),
                equipment = p.equipment?.AllEquipmentListForReading?.Select(eq => new { def = eq.def?.defName, hp = eq.HitPoints }).ToList(),
                apparel = p.apparel?.WornApparel?.Select(a => new { def = a.def?.defName, hp = a.HitPoints }).ToList(),
                inventory = p.inventory?.innerContainer?.Select(i => new { def = i.def?.defName, count = i.stackCount }).ToList(),
                assignedArea = p.playerSettings?.AreaRestrictionInPawnCurrentMap?.Label ?? null,
                ownedRoom = p.ownership?.OwnedRoom?.ID ?? 0,
                relations = p.relations?.DirectRelations?.Select(r => new { def = r.def?.defName, other = r.otherPawn?.thingIDNumber }).ToList(),
                commands = GetPawnCommands(p)
            };

            return JsonConvert.SerializeObject(detail, Formatting.Indented);
        }

        private static object GetTimeState()
        {
            var tm = Find.TickManager;
            var cur = tm?.CurTimeSpeed ?? TimeSpeed.Paused;
            return new
            {
                paused = cur == TimeSpeed.Paused,
                speed = cur.ToString(),                // Paused|Normal|Fast|Superfast|Ultrafast
                ticks = Find.TickManager?.TicksGame ?? 0,
                timeAbs = Find.TickManager?.TicksAbs ?? 0
            };
        }

        private static TimeSpeed ParseTimeSpeed(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return TimeSpeed.Normal;
            switch (s.Trim())
            {
                case "Paused": return TimeSpeed.Paused;
                case "Normal": return TimeSpeed.Normal;
                case "Fast": return TimeSpeed.Fast;
                case "Superfast": return TimeSpeed.Superfast;
                case "Ultrafast": return TimeSpeed.Ultrafast;
                default: throw new Exception("Unknown speed (use Paused|Normal|Fast|Superfast|Ultrafast)");
            }
        }
    }
}

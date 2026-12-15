using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TFTV.TFTVCoop.Net
{
    /// <summary>
    /// One soldier of the character pool: pool\soldier_&lt;Id&gt;.json in the campaign repo.
    /// Appearance is stored by the game's Def names (the same in every install), so a file can be copied as it is into
    /// another campaign's pool. A name that doesn't resolve (null, or a Def a game update removed) is rolled at random.
    /// </summary>
    internal sealed class PoolSoldier
    {
        public int Format = 1;
        public string Id = Guid.NewGuid().ToString("N");
        public string Name = "";
        /// <summary>"Male" or "Female".</summary>
        public string Sex = "Male";
        public string Race;
        public string Face;
        public string Hair;
        public string FacialHair;
        public string HairColor;
        public string EyeColor;
        public string Voice;
        /// <summary>Armour colours and pattern: null keeps the recruiting faction's own.</summary>
        public string ArmorPrimary;
        public string ArmorSecondary;
        public string Pattern;
        /// <summary>Whose recruit they can be: "Phoenix", "NewJericho", "Anu" or "Synedrion"; null: anyone's.</summary>
        public string Faction;
        /// <summary>The class they can be recruited as (a ClassTagDef name, e.g. "Priest_ClassTagDef"); null: any. Only with a Faction.</summary>
        public string Class;
        public string Looks; // armour looks, "Head=ItemDefName;Torso=...;Legs=..." (TFTVCoop/ArmourLooks); given to the recruit
        public string CreatedBy;
        public string UpdatedBy;
        public string UpdatedUtc;

        public PoolSoldier Copy() => (PoolSoldier)MemberwiseClone();
    }

    /// <summary>pool\pool.json in the campaign repo: how the pool is used. No file: the defaults.</summary>
    internal sealed class PoolSettings
    {
        public int Format = 1;
        /// <summary>Percent of new human recruits taken from the pool while it has a soldier free.</summary>
        public int RecruitChance = 100;
    }

    /// <summary>
    /// The character pool on disk, for the mod and the sync (no Unity here).
    ///   coop\pool          the repo's pool as of the last sync (written only by the sync)
    ///   coop\outbox\pool   this player's edits not yet sent: soldier_&lt;id&gt;.json (new or changed), soldier_&lt;id&gt;.delete, pool.json
    /// Reading merges the two, so an edit shows at once. One file per soldier: players editing different soldiers never clash,
    /// and the same soldier edited twice keeps the last one sent.
    /// The pool belongs to the campaign repo, not to one save: copying the repo's pool folder into another campaign's repo
    /// gives that campaign the same pool (which soldiers a campaign has already recruited is kept in its save).
    /// </summary>
    internal static class CoopPool
    {
        internal const string SettingsFile = "pool.json";
        private const string SoldierPrefix = "soldier_";
        private const string DeleteSuffix = ".delete";

        internal static string LocalFolder(string coopFolder) => Path.Combine(coopFolder, "pool");
        internal static string OutboxFolder(string coopFolder) => Path.Combine(coopFolder, "outbox", "pool");

        internal static string SoldierFile(string id) => SoldierPrefix + id + ".json";

        internal static bool IsSoldierFile(string name) =>
            name.StartsWith(SoldierPrefix, StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

        internal static bool IsPoolFile(string name) => IsSoldierFile(name) || string.Equals(name, SettingsFile, StringComparison.OrdinalIgnoreCase);

        /// <summary>The pool as this player sees it: the repo's, with their unsent edits on top; by name.</summary>
        internal static List<PoolSoldier> Soldiers(string coopFolder)
        {
            Dictionary<string, PoolSoldier> soldiers = new Dictionary<string, PoolSoldier>(StringComparer.OrdinalIgnoreCase);
            foreach (string folder in new[] { LocalFolder(coopFolder), OutboxFolder(coopFolder) })
            {
                if (!Directory.Exists(folder))
                {
                    continue;
                }
                foreach (string file in Directory.GetFiles(folder, SoldierPrefix + "*.json"))
                {
                    PoolSoldier soldier = CoopNetFiles.ReadJson<PoolSoldier>(file);
                    if (soldier?.Id != null)
                    {
                        soldiers[soldier.Id] = soldier;
                    }
                }
                foreach (string file in Directory.GetFiles(folder, SoldierPrefix + "*" + DeleteSuffix))
                {
                    soldiers.Remove(IdOf(file));
                }
            }
            return soldiers.Values.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        internal static PoolSettings Settings(string coopFolder) =>
            CoopNetFiles.ReadJson<PoolSettings>(Path.Combine(OutboxFolder(coopFolder), SettingsFile))
            ?? CoopNetFiles.ReadJson<PoolSettings>(Path.Combine(LocalFolder(coopFolder), SettingsFile))
            ?? new PoolSettings();

        internal static void Save(string coopFolder, PoolSoldier soldier)
        {
            string outbox = OutboxFolder(coopFolder);
            Delete(Path.Combine(outbox, SoldierPrefix + soldier.Id + DeleteSuffix));
            CoopNetFiles.WriteJson(Path.Combine(outbox, SoldierFile(soldier.Id)), soldier);
        }

        internal static void Remove(string coopFolder, string id)
        {
            string outbox = OutboxFolder(coopFolder);
            Delete(Path.Combine(outbox, SoldierFile(id)));
            Directory.CreateDirectory(outbox);
            File.WriteAllText(Path.Combine(outbox, SoldierPrefix + id + DeleteSuffix), DateTime.UtcNow.ToString("o"));
        }

        internal static void SaveSettings(string coopFolder, PoolSettings settings) =>
            CoopNetFiles.WriteJson(Path.Combine(OutboxFolder(coopFolder), SettingsFile), settings);

        private static string IdOf(string file)
        {
            string name = Path.GetFileName(file);
            name = name.EndsWith(DeleteSuffix, StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - DeleteSuffix.Length) : Path.GetFileNameWithoutExtension(name);
            return name.Substring(SoldierPrefix.Length);
        }

        private static void Delete(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        // ------------------------------------------------------------ for the sync

        /// <summary>Applies this player's unsent edits to the repo's pool folder; returns them with their write times.</summary>
        internal static Dictionary<string, DateTime> Stage(string coopFolder, string repoPool)
        {
            Dictionary<string, DateTime> staged = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            string outbox = OutboxFolder(coopFolder);
            if (!Directory.Exists(outbox))
            {
                return staged;
            }
            foreach (string file in Directory.GetFiles(outbox))
            {
                string name = Path.GetFileName(file);
                if (name.EndsWith(DeleteSuffix, StringComparison.OrdinalIgnoreCase) && name.StartsWith(SoldierPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    Delete(Path.Combine(repoPool, SoldierFile(IdOf(file))));
                }
                else if (IsPoolFile(name))
                {
                    Directory.CreateDirectory(repoPool);
                    File.Copy(file, Path.Combine(repoPool, name), true);
                }
                else
                {
                    continue; // e.g. a .tmp being written
                }
                staged[file] = File.GetLastWriteTimeUtc(file);
            }
            return staged;
        }

        /// <summary>After a successful push: sent edits leave the outbox (unless the player changed them again meanwhile).</summary>
        internal static void Sent(Dictionary<string, DateTime> staged)
        {
            foreach (KeyValuePair<string, DateTime> file in staged)
            {
                if (File.Exists(file.Key) && File.GetLastWriteTimeUtc(file.Key) == file.Value)
                {
                    File.Delete(file.Key);
                }
            }
        }

        /// <summary>Makes coop\pool a copy of the repo's pool folder.</summary>
        internal static void Mirror(string repoPool, string coopFolder)
        {
            string local = LocalFolder(coopFolder);
            Directory.CreateDirectory(local);
            HashSet<string> inRepo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(repoPool))
            {
                foreach (string file in Directory.GetFiles(repoPool))
                {
                    string name = Path.GetFileName(file);
                    if (!IsPoolFile(name))
                    {
                        continue;
                    }
                    inRepo.Add(name);
                    string target = Path.Combine(local, name);
                    if (File.Exists(target) && File.ReadAllText(target) == File.ReadAllText(file))
                    {
                        continue;
                    }
                    File.Copy(file, target + ".tmp", true);
                    CoopNetFiles.Replace(target + ".tmp", target);
                }
            }
            foreach (string file in Directory.GetFiles(local))
            {
                if (!inRepo.Contains(Path.GetFileName(file)))
                {
                    File.Delete(file);
                }
            }
        }

        internal static bool Pending(string coopFolder)
        {
            string outbox = OutboxFolder(coopFolder);
            return Directory.Exists(outbox) && Directory.GetFiles(outbox).Any(f => IsPoolFile(Path.GetFileName(f)) || f.EndsWith(DeleteSuffix, StringComparison.OrdinalIgnoreCase));
        }
    }
}

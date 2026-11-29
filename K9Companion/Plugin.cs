using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace K9Companion
{
    [BepInPlugin(Id, "JRS-K9Companion", Version)]
    // The dogs live in a Hideout Extensions room of their own (KennelsRoom), and the kennel moves from the overview with it.
    [BepInDependency("jrs.hideoutextensions", "1.3.0")]
    [BepInDependency("com.fika.core", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("jrs.hideoutinteriors", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Id = "jrs.k9companion";
        public const string Version = "1.5.2";
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Active, CombatMode, SurvivalNeeds, AutoFeedInHideout, CarryOverInjuries;
        internal static ConfigEntry<DogApproach> ApproachMode;
        internal static ConfigEntry<float> AutoRushRange, DefendRange;
        internal static ConfigEntry<float> HungerDecayRate, ThirstDecayRate;
        internal static ConfigEntry<float> OrderRange;
        internal static ConfigEntry<int> ValuableAlert;
        internal static ConfigEntry<float> BiteStagger, BiteCooldown, Distance, Scale, WalkSpeed, RunSpeed, SprintSpeed, RunDistance, SprintDistance, DogHealth, EngageDistance, BitesToKill, BossBitesToKill;
        internal static ConfigEntry<Aggression> DogAggression;
        internal static ConfigEntry<KeyboardShortcut> Recall;
        internal static string AssetFolder;
        private Harmony harmony;
        private static Plugin instance;
        // What runs the dog's background jobs.
        internal static MonoBehaviour Runner => instance;
        internal static void SaveName(string name) { DogName.Value = name; instance.Config.Save(); }        private float nextHideout, nextOwnerCheck;
        private bool ready;
        internal static ConfigEntry<bool> Hideout, Sounds, RareWhine, Roam;
        internal static ConfigEntry<string> DogName, Language;
        internal static ConfigEntry<float> Volume, BreathingVolume;
        internal static ConfigEntry<KeyboardShortcut> Stay, Lie, Rename, Pet, Feed, Water, DogCamKey;
        internal static ConfigEntry<bool> DogCamShow;
        internal static ConfigEntry<bool> SoloRaidsOnly, DownedInsteadOfKilled, HealthBar, HealthBarFade, GodMode, ControlAfterDeath, SnowOnDog;
        internal static ConfigEntry<bool> ScrollingTabs, KennelFoundInRaid;
        internal static ConfigEntry<KeyboardShortcut> LeaveDog, DogJump, DogDoor;
        internal static ConfigEntry<HealthBarPlace> HealthBarAt;
        internal static ConfigEntry<KeyboardShortcut> Bring;
        internal static ConfigEntry<float> BleedOutTime, CarryLimit;
        internal static ConfigEntry<float> DogCamSize;
        internal static ConfigEntry<int> DogCamFps;
        internal static ConfigEntry<DogCamQuality> DogCamQuality;
        // Experiments with the feed's picture, off unless switched on (F12): the game's grass, your view's lighting, cloud
        // and water steps, and its extra colour effects. Each can be flipped in a raid to see what it does.
        internal static ConfigEntry<bool> DogCamGrass;
        internal static ConfigEntry<DogCamPlace> DogCamPosition;
        internal static ConfigEntry<float> DogCamNudgeX, DogCamNudgeY;
        private ConfigEntry<KeyboardShortcut> Key(string name, KeyCode key, string description, params KeyCode[] modifiers)
            => Config.Bind("Controls", name, new KeyboardShortcut(key, modifiers), description);
        private ConfigEntry<KeyboardShortcut> AdvKey(string name, KeyCode key, string description, params KeyCode[] modifiers)
            => Config.Bind("Controls", name, new KeyboardShortcut(key, modifiers), Adv(description));

        // Fine-tuning that the F12 window keeps out of sight until "Advanced settings" is ticked. Shown without it: the
        // dog on or off (raids, hideout, solo), combat mode, aggression and god mode, hunger and thirst, found-in-raid
        // kennel materials, the health bar, the scrolling tab bar, sound on and its volume, and the recall, stay and
        // camera keys. Everything else is behind it.
        private static ConfigDescription Adv(string text, AcceptableValueBase range = null)
            => new ConfigDescription(text, range, new ConfigurationManagerAttributes { IsAdvanced = true });

        private void Awake()
        {
            Log = Logger; instance = this;
            Active = Config.Bind("General", "Enabled", true, "Spawn your companion in raids.");
            SoloRaidsOnly = Config.Bind("General", "Solo raids only", false,
                "On: the dog only comes on raids where you're the only player, and stays home in a Fika group (also in the DOG tab, " +
                "under Behaviour: GROUP RAIDS). This is your own dog only: to keep every dog out of group raids, the server's owner sets soloOnly " +
                "in the server mod's config.jsonc.");
            Distance = Config.Bind("Movement", "FollowDistance", 2f,
                Adv("Where the dog stops beside you, in metres.", new AcceptableValueRange<float>(1.5f, 8f)));
            RunDistance = Config.Bind("Movement", "RunDistance", 6f,
                Adv("Further than this from you the dog runs instead of walking.", new AcceptableValueRange<float>(3f, 20f)));
            SprintDistance = Config.Bind("Movement", "SprintDistance", 15f,
                Adv("Further than this from you the dog sprints to catch up.", new AcceptableValueRange<float>(8f, 40f)));
            WalkSpeed = Config.Bind("Movement", "WalkSpeedMultiplier", 1f,
                Adv("Scales walking and sneaking speed; animation playback follows.", new AcceptableValueRange<float>(.5f, 2f)));
            RunSpeed = Config.Bind("Movement", "RunSpeedMultiplier", 1f,
                Adv("Scales trotting and running speed; animation playback follows.", new AcceptableValueRange<float>(.5f, 2f)));
            SprintSpeed = Config.Bind("Movement", "SprintSpeedMultiplier", 1f,
                Adv("Scales sprinting speed; animation playback follows.", new AcceptableValueRange<float>(.5f, 2f)));
            CombatMode = Config.Bind("Combat", "CombatMode", false,
                "Off: the dog only follows and obeys commands. AI ignore it, it cannot attack, and it cannot be hurt or killed. " +
                "On: the dog can attack, hostile AI can shoot it, and it can always be killed.");
            // As a working patrol dog: it alerts its handler and goes in on command (or, trained for handler protection,
            // when you're attacked); it never picks fights on its own unless set to Aggressive.
            DogAggression = Config.Bind("Combat", "Dog aggression", Aggression.Passive,
                "Only used when CombatMode is on. Passive: alerts you to enemies (growls, barks, tells you where) and attacks only when " +
                "ordered (Over There). Defensive: also goes for enemies that target, shoot or hurt you or the dog. Aggressive: also " +
                "attacks any hostile AI it detects within the engagement distance.");
            EngageDistance = Config.Bind("Combat", "Maximum engagement distance", DogRules.DefaultEngage,
                Adv("How far from you, in metres, the dog will go after an enemy.", new AcceptableValueRange<float>(5f, 60f)));
            ApproachMode = Config.Bind("Combat", "Approach", DogApproach.Auto,
                Adv("How the dog goes for an enemy. Auto: straight in if it's really close, and works its way in out of sight if it's further off, " +
                "changing as the distance does. Stealth: always works its way in out of sight (behind buildings, walls and bushes), then rushes the " +
                "last few metres. Direct: runs straight at it."));
            AutoRushRange = Config.Bind("Combat", "Auto approach: rush within", 14f, Adv(
                "Under the Auto approach, an enemy this close (in metres) gets a straight attack.", new AcceptableValueRange<float>(5f, 40f)));
            DefendRange = Config.Bind("Combat", "Defend range", 100f, Adv(
                "With 'defends you' or 'any enemy', how far from you (in metres) the dog goes after someone shooting at you or at it, with no order needed. " +
                "Fights it starts for any other reason stay within the maximum engagement distance.", new AcceptableValueRange<float>(10f, 300f)));
            ValuableAlert = Config.Bind("Search", "Valuable alert (roubles)", 40000, Adv(
                "In raids the dog barks once at loot near it (loose or in a container) worth at least this much each, and says what and where. 0 = off.",
                new AcceptableValueRange<int>(0, 1000000)));
            OrderRange = Config.Bind("Combat", "Ordered attack range", 150f, Adv(
                "How far away you can send the dog with Over There: at an enemy you aim at (or near), or to hunt where you aim. " +
                "Fights it starts on its own stay within the maximum engagement distance.", new AcceptableValueRange<float>(25f, 300f)));
            BitesToKill = Config.Bind("Combat", "Bites to kill", DogRules.DefaultBites, Adv(
                "The dog goes for the throat, under the helmet and any collar: how many bites kill a scav, PMC or player, armour or not. " +
                "A fraction mixes the two either side: 2.5 = two bites for half of them, three for the rest.", new AcceptableValueRange<float>(1f, 10f)));
            BossBitesToKill = Config.Bind("Combat", "Bites to kill a boss", DogRules.DefaultBossBites, Adv(
                "The same for bosses (their guards count as everyone else).", new AcceptableValueRange<float>(1f, 20f)));
            BiteCooldown = Config.Bind("Combat", "Bite cooldown", DogRules.DefaultCooldown,
                Adv("Seconds between bites.", new AcceptableValueRange<float>(.8f, 5f)));
            BiteStagger = Config.Bind("Combat", "Bite stagger", .5f,
                Adv("Seconds a bitten enemy is thrown off (loses its aim, shoots badly) before it turns on the dog. 0 turns it off.", new AcceptableValueRange<float>(0f, 3f)));
            DogHealth = Config.Bind("Combat", "Dog health", DogRules.DefaultHealth,
                Adv("Hit points per raid when CombatMode is on.", new AcceptableValueRange<float>(30f, 1000f)));
            DownedInsteadOfKilled = Config.Bind("Combat", "Downed instead of killed", false,
                Adv("When the dog's health runs out in a raid it collapses instead of dying, and you can revive it with a K9 veterinary kit " +
                "(look at it and press your interact key, or use the kit). It gets up at 35% health. Enemies leave it alone while it's down. " +
                "If it isn't revived in time, or the raid ends first, that counts as the dog being killed."));
            GodMode = Config.Bind("Combat", "God mode", false,
                "The dog fights as usual (with combat mode on) but can't be hurt or killed: hits do nothing to it. Bots still shoot at it.");
            ControlAfterDeath = Config.Bind("Combat", "Control the dog when you die", false, Adv(
                "When you're killed in a raid with your dog alive, you carry on as the dog instead of the raid ending: WASD to move " +
                "(Shift to sprint, Ctrl to sneak), the mouse to look, Space to jump, left click to attack the enemy you're looking at. " +
                "Get the dog to an open extract and it comes home with its jacket and what's in it. Your own gear is lost as usual."));
            LeaveDog = AdvKey("Stop controlling the dog", KeyCode.Return, "While you're controlling the dog after dying: end the raid now.");
            DogJump = AdvKey("Dog jump", KeyCode.Space, "While you're controlling the dog after dying: jump (over a fence, a crate, a gap).");
            DogDoor = AdvKey("Dog: open door", KeyCode.F, "While you're controlling the dog after dying: nose open the door in front of it (not a locked one).");
            BleedOutTime = Config.Bind("Combat", "Downed: time to revive", 180f, Adv(
                "Seconds you have to revive a downed dog. Treating it stops the clock. 0 = as long as the raid lasts.", new AcceptableValueRange<float>(0f, 600f)));
            SurvivalNeeds = Config.Bind("Survival", "EnableSurvivalNeeds", true,
                "Hunger and thirst. They drop slowly while you play, are saved between raids and restarts, and only ever slow the dog down " +
                "(in combat mode); they never hurt or kill it.");
            HungerDecayRate = Config.Bind("Survival", "HungerDecayRate", 8f,
                Adv("Hunger lost per hour of raid time, in percent (half that while resting in the hideout).", new AcceptableValueRange<float>(0f, 50f)));
            ThirstDecayRate = Config.Bind("Survival", "ThirstDecayRate", 12f,
                Adv("Thirst lost per hour of raid time, in percent (half that while resting in the hideout).", new AcceptableValueRange<float>(0f, 50f)));
            AutoFeedInHideout = Config.Bind("Survival", "AutoFeedInHideout", true,
                Adv("In the hideout, top up nearly empty dishes from your stash and gear automatically (dog food or meat, and water)."));
            CarryOverInjuries = Config.Bind("Survival", "CarryOverInjuries", true,
                Adv("Wounds from a combat-mode raid stay with the dog until they heal (resting at the kennel, or a medical kit in the DOG tab). " +
                "Below 25% health the dog stays home. Off: the dog starts every raid at full health, as before 0.16."));
            CombatMode.SettingChanged += (_, __) => Log.LogInfo("Combat mode " + (CombatMode.Value ? "on" : "off") + ": " + Describe(Rules(false)));
            DogAggression.SettingChanged += (_, __) => Log.LogInfo("Dog aggression: " + Describe(Rules(false)));
            GodMode.SettingChanged += (_, __) => Log.LogInfo("Dog god mode " + (GodMode.Value ? "on" : "off") + ": " + Describe(Rules(false)));
            CarryLimit = Config.Bind("Movement", "Carry limit (kg)", 0f, Adv(
                "How much the dog's jacket and what's in it can weigh in a raid before the dog slows down: slower in proportion above it, " +
                "down to half speed at most. 0 = no limit. What the dog carries never counts towards your own weight.", new AcceptableValueRange<float>(0f, 200f)));
            Scale = Config.Bind("Appearance", "Scale", 1f,
                Adv("Dog size; applied when it spawns.", new AcceptableValueRange<float>(0.5f, 2f)));
            SnowOnDog = Config.Bind("Appearance", "Snow on the dog", false, Adv(
                "On snowy maps the game paints snow over the ground and everything else that isn't a person. Off: the dog " +
                "stays clear of it, as you and the bots do. On: it gets the same snow as the ground."));
            Recall = Config.Bind("Controls", "Recall", new KeyboardShortcut(KeyCode.F8), "Call the dog back: it runs to you and follows again.");
            Bring = AdvKey("Bring dog to me", KeyCode.F8, "Put the dog straight in front of you (for when it's stuck), following you again. " +
                "Also in the DOG commands of the Y menu.", KeyCode.LeftShift);
            HealthBar = Config.Bind("Display", "Dog health bar", true,
                "In raids with combat mode on, the dog's name and health floating over its head, seen through walls.");
            HealthBarAt = Config.Bind("Display", "Dog health bar position", HealthBarPlace.OverTheDog, Adv(
                "Over the dog: floating over its head, seen through walls. Under your health: in one place on your HUD, top left " +
                "under your health figure (under the dog camera if that's there too)."));
            HealthBarFade = Config.Bind("Display", "Fade health bar near your crosshair", true, Adv(
                "Over the dog: the bar fades out as it nears the middle of the screen, and further out while you aim down sights, " +
                "so it never covers what the dog's fighting."));
            ScrollingTabs = Config.Bind("Display", "Scrolling tab bar", true,
                "The character screen's tab bar scrolls sideways (mouse wheel, or the arrows at its right end) when other mods' tabs " +
                "don't all fit. Turn it off if another mod already does this for every screen: the DOG tab is still added, and " +
                "the bar is left as the game and the other mods have it. Takes effect the next time the character screen opens.");
            Hideout = Config.Bind("Hideout", "Enabled", true, "Spawn in the hideout as well as raids.");
            KennelFoundInRaid = Config.Bind("Hideout", "Found-in-raid kennel materials", false,
                "On: building a kennel level takes found-in-raid materials only (roubles aside), like the game's own hideout upgrades " +
                "on hardcore settings: they show the found-in-raid mark, only those count, and only those are handed over. Off: any of " +
                "them will do. Takes effect the next time a kennel's screen opens. The server's owner can fix it for everyone " +
                "(kennelFoundInRaid in the server mod's config.jsonc), and then this does nothing.");
            Roam = Config.Bind("Hideout", "Wander when bored", true, Adv("After resting a while the dog gets up, wanders round the hideout, comes to say hello, then goes back to its bed."));
            DogName = Config.Bind("Appearance", "Name", "K9", Adv("Name on the collar tag and command display."));            Sounds = Config.Bind("Audio", "Enabled", true, "Play companion sounds and recall whistle locally.");
            RareWhine = Config.Bind("Audio", "Rare whining", true, Adv("Occasional quiet whine while resting; suppressed when crouching."));
            Volume = Config.Bind("Audio", "Volume", 0.35f, new ConfigDescription("Local companion sound volume.", new AcceptableValueRange<float>(0, 1)));
            BreathingVolume = Config.Bind("Audio", "Breathing volume", 0.175f, Adv(
                "How loud the dog's panting is, next to its other sounds. It only pants after a hard run (keeping up with you sprinting, or a chase), and is quiet otherwise. 0 = silent.",
                new AcceptableValueRange<float>(0, 1)));
            Stay = Key("Stay or follow", KeyCode.F7, "Toggle stay and follow.");
            Lie = AdvKey("Lie down", KeyCode.F7, "Lie down here.", KeyCode.LeftShift);
            Rename = AdvKey("Rename dog", KeyCode.F9, "Open the in-game dog naming dialog when nearby.");
            Pet = AdvKey("Pet", KeyCode.F10, "Pet the dog when within 2.5 metres (also in its interact menu).");
            Feed = AdvKey("Food", KeyCode.F9, "Refill the food dish in the hideout.", KeyCode.LeftShift);
            Water = AdvKey("Water", KeyCode.F10, "Refill the water dish in the hideout.", KeyCode.LeftShift);
            DogCamKey = Key("Dog camera", KeyCode.F6, "Show or hide the dog camera feed (raids, when the dog wears a camera).");
            DogCamShow = Config.Bind("Dog camera", "Show feed", true,
                Adv("Top left of the screen in a raid: what the dog's camera sees, when it wears the camera vest or the clip-on action camera."));
            DogCamSize = Config.Bind("Dog camera", "Size", .24f, Adv("Height of the feed, as a share of the screen's height.", new AcceptableValueRange<float>(.12f, .45f)));
            DogCamFps = Config.Bind("Dog camera", "Frames per second", 15, Adv(
                "How often the feed updates. Each update draws the scene once more, so lower is cheaper.", new AcceptableValueRange<int>(5, 30)));
            DogCamPosition = Config.Bind("Dog camera", "Position", DogCamPlace.UnderHealth,
                Adv("Where the feed shows: top left under your health figure, clear of your status " +
                "effects; the top left corner; or top right."));
            DogCamNudgeX = Config.Bind("Dog camera", "Move right", 0f, Adv(
                "Moves the feed from its Position, as a share of the screen's width (negative moves it left).", new AcceptableValueRange<float>(-.8f, .8f)));
            DogCamNudgeY = Config.Bind("Dog camera", "Move down", 0f, Adv(
                "Moves the feed from its Position, as a share of the screen's height (negative moves it up). " +
                "For top right, about 0.06 clears a raid timer there.", new AcceptableValueRange<float>(-.8f, .8f)));
            DogCamQuality = Config.Bind("Dog camera", "Resolution", K9Companion.DogCamQuality.Medium,
                Adv("Low: 384x216, no shadows or grass, less detail (cheapest). Medium: 640x360 with grass, haze and shadows close by. " +
                "High: as sharp as the feed is on screen (up to 960x540), full detail, shadows further out. Higher costs more."));
            DogCamGrass = Config.Bind("Dog camera", "Grass", true,
                Adv("Draw the game's grass and bushes in the feed (Medium and High). Off is a little cheaper."));
            Language = Config.Bind("Display", "Language", "auto", Adv(
                "Language of the mod's own text: auto follows the game's; or a file name from the mod's lang folder without .json (en, ru...). " +
                "To translate, copy lang/en.json to lang/<language>.json (ru, fr, ge, es...) and replace the English on the right of each line."));
            // After every setting is bound: it updates some of them. A failure here mustn't stop the dog loading.
            try { Retire(); } catch (Exception e) { Logger.LogError("Updating old settings failed (they stay as they were): " + e); }
            AssetFolder = Path.GetDirectoryName(Info.Location);
            foreach (var file in new[] { "k9dog.dog", "k9dog.png" })
                if (!File.Exists(Path.Combine(AssetFolder, file)))
                {
                    Logger.LogError($"Missing {file} in {AssetFolder}. Install the complete package.");
                    return;
                }
            ready = true;
            DogModel.WarmUp(Breed.Shepherd);
            harmony = new Harmony(Id);
            harmony.Patch(AccessTools.Method(typeof(GameWorld), nameof(GameWorld.OnGameStarted)),
                postfix: new HarmonyMethod(typeof(Plugin), nameof(RaidStarted)));
            // Each feature hooks in on its own, so one that fails to patch can't take the others down with it.
            PatchFeature("the hideout screen (found without searching the scene)", HideoutScreenHook.Patch);
            PatchFeature("rename dialog", RenameDialog.PatchInput);
            PatchFeature("DOG gesture menu", DogMenu.Patch);
            PatchFeature("dog jacket raid trip", DogBag.Patch);
            PatchFeature("the map's navmesh on a Fika client", DogNavMesh.Patch);
            PatchFeature("dog gear (jacket slot and icons)", DogGearPatches.Patch);
            PatchFeature("dog interactions (interact key, right-click feeding)", DogInteraction.Patch);
            PatchFeature("dog on the raid screen", DogLobby.Patch);
            PatchFeature("dog gear models (inspect, on the ground)", GearVisuals.Patch);
            PatchFeature("DOG tab", DogTab.Patch);
            PatchFeature("NPC targeting", DogThreat.Patch);
            PatchFeature("controlling the dog after you die", DogControlPatches.Patch);
            PatchFeature("the dog hearing gunfire at you", DogThreat.PatchGunfire);
            PatchFeature("the bodies of those the dog kills", DogKill.Patch);
            PatchFeature("K9 quest events (kills with the dog)", K9Events.Patch);
            PatchFeature("K9 Kennel in the Rest Space", KennelUi.Patch);
            PatchFeature("K9 Kennel icon hover", KennelIcon.Patch);
            PatchFeature("kennel lamps following the hideout's light switch", KennelLights.Patch);
            PatchFeature("the K9 kennels room (Hideout Extensions)", _ => KennelsRoom.Hook());
            DogNet.Load();
            Logger.LogInfo($"K9 Companion {Version} loaded from {AssetFolder}.");
        }

        private void PatchFeature(string feature, Action<Harmony> patch)
        {
            try { patch(harmony); }
            catch (Exception e) { Logger.LogError($"The {feature} couldn't be set up and won't work this session: {e}"); }
        }

        // Carries the old follow distance over and drops settings from earlier versions that no longer do anything.
        private void Retire()
        {
            // Version 2: dog health default raised from 150 to 300; an untouched old default is moved up with it.
            var configVersion = Config.Bind("Internal", "Config version", 1, new ConfigDescription("Used to update old settings. Do not edit.", null,
                new ConfigurationManagerAttributes { Browsable = false }));
            if (configVersion.Value < 2 && Mathf.Approximately(DogHealth.Value, 150f)) DogHealth.Value = DogRules.DefaultHealth;
            // Version 3: the dog attacks only on command by default (it used to default to Defensive).
            if (configVersion.Value < 3 && DogAggression.Value == Aggression.Defensive) DogAggression.Value = Aggression.Passive;
            // Version 4: breathing at half its old default; a bite throws a bot off for less long, so it fights the dog.
            if (configVersion.Value < 4 && Mathf.Approximately(BreathingVolume.Value, .35f)) BreathingVolume.Value = .175f;
            if (configVersion.Value < 4 && Mathf.Approximately(BiteStagger.Value, 1.2f)) BiteStagger.Value = .5f;
            // 0.23.0 put the dog camera on F8, which is Recall.
            if (configVersion.Value < 4 && DogCamKey.Value.MainKey == KeyCode.F8 && !DogCamKey.Value.Modifiers.Any()) DogCamKey.Value = new KeyboardShortcut(KeyCode.F6);
            // Version 5: stealth on or off became an approach with three settings, and Auto is what stealth on now means.
            if (configVersion.Value < 5)
            {
                var stealth = Config.Bind("Combat", "Stealth approach", true);
                if (!stealth.Value) ApproachMode.Value = DogApproach.Direct;
                Config.Remove(stealth.Definition);
            }
            configVersion.Value = 5;
            // Removed in 0.9.0: loot retrieval, the double-tap wheel and the on-screen controls box.
            foreach (string key in new[] { "EnableLootRetrieval", "MaxRetrievalDistance", "MaxItemWeight", "MaxItemSize", "LootWhitelistEnabled", "LootWhitelist" })
                Drop("Loot retrieval", key);
            foreach (string key in new[] { "Enabled", "Double-tap window", "Mouse sensitivity" }) Drop("Command wheel", key);
            Drop("Combat", "Loot retrieval"); Drop("Display", "Show controls"); Drop("Controls", "Show controls");
            // Removed in 0.38.0: a bite's damage became bites to kill.
            Drop("Combat", "Bite damage");
            var legacy = Config.Bind("Following", "Follow distance", 2.5f);
            if (Mathf.Abs(legacy.Value - 2.5f) > .001f) Distance.Value = Mathf.Clamp(legacy.Value, 1.5f, 8f);
            Config.Remove(legacy.Definition);
            Config.Remove(Config.Bind("Combat", "Attack command", false).Definition);
            Config.Remove(Config.Bind("Appearance", "Armour vest", false).Definition);
            Config.Remove(Config.Bind("Controls", "Attack", KeyboardShortcut.Empty).Definition);
            Config.Remove(Config.Bind("Controls", "Fetch loot", KeyboardShortcut.Empty).Definition);
            // Removed in 0.32.0: the dog camera's experiments. Grass is an ordinary Dog camera setting now; the feed gets the
            // rest its own way.
            foreach (string key in new[] { "Grass", "Lighting, clouds and water", "Extra colour effects", "Everything my camera has" })
                Drop("Dog camera (experimental)", key);
            Config.Save();
        }

        // Binding a leftover entry first is what lets Remove take it out of the file.
        private void Drop(string section, string key) => Config.Remove(Config.Bind(section, key, "").Definition);

        // The one place raw combat settings turn into permissions; everything else reads this.
        internal static DogRules Rules(bool hideout) => DogRules.Resolve(Combat, Aggressiveness,
            ServerRules.EngageDistance ?? EngageDistance.Value,
            ServerRules.BitesToKill ?? BitesToKill.Value, ServerRules.BossBitesToKill ?? BossBitesToKill.Value, MaxHealth, !hideout, ServerRules.BiteCooldown ?? BiteCooldown.Value, God);

        // A setting as it counts: what the server's owner has fixed for everyone (ServerRules), else your own.
        internal static bool Combat => ServerRules.CombatMode ?? CombatMode.Value;
        internal static Aggression Aggressiveness => ServerRules.Aggression ?? DogAggression.Value;
        internal static DogApproach Approaching => ServerRules.Approach ?? ApproachMode.Value;
        internal static float AutoRush => ServerRules.AutoRushRange ?? AutoRushRange.Value;
        // Never less than how far it'd go after anyone anyway.
        internal static float DefendReach => Mathf.Max(ServerRules.DefendRange ?? DefendRange.Value, ServerRules.EngageDistance ?? EngageDistance.Value);
        internal static float OrderReach => ServerRules.OrderRange ?? OrderRange.Value;
        internal static float Stagger => ServerRules.BiteStagger ?? BiteStagger.Value;
        internal static float MaxHealth => ServerRules.DogHealth ?? DogHealth.Value;
        internal static bool SoloOnly => ServerRules.SoloOnly ?? SoloRaidsOnly.Value;
        internal static bool Downable => ServerRules.DownedMode ?? DownedInsteadOfKilled.Value;
        internal static bool God => ServerRules.GodMode ?? GodMode.Value;
        internal static bool CarryOnAsDog => ServerRules.ControlAfterDeath ?? ControlAfterDeath.Value;
        internal static float BleedOut => ServerRules.BleedOutTime ?? BleedOutTime.Value;
        internal static float CarryLimitNow => ServerRules.CarryLimit ?? CarryLimit.Value;

        private static string Describe(DogRules r) => r.Combat
            ? $"{r.Aggression}, auto-engage {r.AutoEngage}, cooldown {r.BiteCooldown:0.0} s, engage {r.EngageDistance:0} m, bites to kill {r.BitesToKill:0.#} (bosses {r.BossBitesToKill:0.#}), health {r.Health:0}, {(r.Immortal ? "god mode" : "mortal")}"
            : "passive, immortal, not targeted";

        internal static Tuning Tuning => TuningFor(Pack.ActiveBreed);

        // The settings, for a dog of that breed (its gaits' own speeds, and how much it quickens them).
        internal static Tuning TuningFor(Breed breed)
        {
            breed = breed ?? Breed.Shepherd;
            return new Tuning
            {
                Walk = WalkSpeed.Value, Run = RunSpeed.Value, Sprint = SprintSpeed.Value, Follow = Distance.Value,
                RunFrom = Mathf.Max(RunDistance.Value, Distance.Value + 1), SprintFrom = Mathf.Max(SprintDistance.Value, RunDistance.Value + 4),
                Authored = breed.Authored, Cadence = breed.Cadence, Stride = breed.Stride, Burst = breed.Burst,
                Stretch = breed.Stretch, MaxPlayback = breed.MaxPlayback
            };
        }

        // Work from another thread (a server reply) that changes game objects: run at the next frame.
        private static readonly System.Collections.Concurrent.ConcurrentQueue<Action> mainThread = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        internal static void OnMainThread(Action action) => mainThread.Enqueue(action);

        /// <summary>
        /// The active dog is another one now (or its coat changed): the hideout's dog, the one made ready for a raid and the
        /// raid screen's are made again as that dog, and the dogs at their kennels are looked at again.
        /// </summary>
        internal static void DogChanged()
        {
            try { DogPreload.Release(); } catch (Exception e) { Log.LogWarning("Dropping the prepared dog: " + e.Message); }
            try { DogLobby.Release(); } catch (Exception e) { Log.LogWarning("Dropping the preview dog: " + e.Message); }
            if (hideoutDog != null) { UnityEngine.Object.Destroy(hideoutDog.gameObject); hideoutDog = null; }
            if (instance != null) instance.nextHideout = 0;
            KennelResidents.Refresh();
        }

        private static void RaidStarted(GameWorld __instance)
        {
            // The raid screens' preview dog isn't needed once a game world (raid or hideout) is up.
            try { DogLobby.Release(); } catch (Exception e) { Log.LogWarning("Dropping the preview dog: " + e.Message); }
            try { DogThreat.Prune(); } catch (Exception e) { Log.LogWarning("Dropping the last raid's bots: " + e.Message); }
            try
            {
                // A Fika headless host has no player of its own to follow (other players' dogs still show up through DogNet).
                if (DogNet.Headless) return;
                if (__instance == null || string.Equals(__instance.LocationId, "hideout", StringComparison.OrdinalIgnoreCase) || __instance.MainPlayer is HideoutPlayer) return;
                // For this raid only, dog or no dog: left over from a raid without one, it kept the next raid's navmesh from
                // loading on a Fika client (DogNavMesh), and the dog had nowhere to stand.
                bool? decided = DogBag.Deployed;
                DogBag.Deployed = null;
                if (!Active.Value || __instance.GetComponent<Companion>() != null) return;
                bool deployed = decided ?? K9.NotDeployable(__instance.MainPlayer?.Side == EPlayerSide.Savage) == null;
                // Fika only knows who's in the raid for certain now: a host decides before everyone has joined. Any jacket
                // already on its way stays with your gear: back in the stash when you get out, as usual.
                if (deployed && SoloOnly && DogNet.InGroup)
                {
                    deployed = false;
                    K9.RaidStart(false);
                    EFT.Communications.NotificationManager.DisplayWarningNotification(DogName.Value + " stays out of this raid: solo raids only.");
                }
                if (!deployed) { DogPreload.Release(); Log.LogInfo("No dog this raid (" + (K9.NotDeployable(__instance.MainPlayer?.Side == EPlayerSide.Savage) ?? "not deployed") + ")."); return; }
                __instance.gameObject.AddComponent<Companion>();
            }
            catch (Exception e) { Log.LogError("Dog raid setup failed: " + e); }
        }

        // The hideout's dog, once attached (so the scene isn't searched again).

        private static Companion hideoutDog;
        internal static Companion HideoutDog => hideoutDog;

        private void Update()
        {
            if (!ready) return;
            while (mainThread.TryDequeue(out Action action))
            {
                try { action(); }
                catch (Exception e) { Log.LogError("K9: " + e); }
            }
            K9.Tick();
            KennelResidents.Tick();
            if (Companion.Raid == null) K9.Recover(); else K9.NotResting();
            if (!Active.Value || !Hideout.Value || Time.unscaledTime < nextHideout) return;
            nextHideout = Time.unscaledTime + 2;
            // Only in the hideout, and only until its dog is there: what follows searches the whole scene, which was a stall
            // every two seconds in a raid (a far bigger scene) and in the menus before the hideout had loaded. The game makes
            // the hideout's world before its player, so without that world there's no player to look for.
            bool world = Comfort.Common.Singleton<GameWorld>.Instantiated;
            if (Companion.Raid != null || (world && !(Comfort.Common.Singleton<GameWorld>.Instance is HideoutGameWorld))) return;
            if (hideoutDog != null && hideoutDog.HideoutOwner != null) return;
            // Only a dog you own lives in the hideout. A new handler's ownership is looked up again now and then, so the
            // dog from Trust Is Earned turns up without a restart.
            if (K9.SessionProfile != null && (!K9.Loaded || (world && !K9.Owned && Time.unscaledTime >= nextOwnerCheck)))
            { nextOwnerCheck = Time.unscaledTime + 30; K9.RefreshInBackground(); }
            if (!world || !K9.Owned) return;
            // Hideout does not share the raid GameWorld/MainPlayer lifecycle.
            // The hideout's player exists (switched off) from the loading screen on, while the overview shows; the dog
            // lives on its own object so it's there before you click Enter.
            var dogs = UnityEngine.Object.FindObjectsOfType<Companion>(true);
            hideoutDog = dogs.FirstOrDefault(c => c.HideoutOwner != null);
            var bound = dogs.Select(c => c.HideoutOwner).Where(p => p != null).ToList();
            foreach (var player in UnityEngine.Object.FindObjectsOfType<HideoutPlayer>(true))
            {
                if (player.HealthController == null || bound.Contains(player)) continue;
                var host = new GameObject("K9 hideout companion");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(host, player.gameObject.scene);
                hideoutDog = host.AddComponent<Companion>();
                hideoutDog.BindHideout(player);
                Log.LogInfo("Hideout companion attached to " + player.name);
            }
        }

        private void OnApplicationQuit() { NeedsStore.Save(); }
        private void OnDestroy() { RenameDialog.Close(); harmony?.UnpatchSelf(); }
    }

    internal enum Aggression { Passive, Defensive, Aggressive }

    internal enum DogCamQuality { Low, Medium, High }

    // UnderHealth was NextToHealth before 1.2.0 (beside the health figure, over the status effects); an old setting reads as the default.
    internal enum DogCamPlace { UnderHealth, TopLeft, TopRight }

    internal enum HealthBarPlace { OverTheDog, UnderYourHealth }

    internal enum DogOrder { OverThere, ComeHere, Sit, LieDown, OpenBag, Feed, Water, GoToBed, Stay, Follow, Search, FetchMeds, FetchFood, AttackMode, ApproachMode, BringHere }

    // How it goes for an enemy. Auto: straight at one really close, stalking one further off, changing as the distance does.
    internal enum DogApproach { Auto, Stealth, Direct }

    /// <summary>
    /// What the dog is actually allowed to do, worked out in one place from the raw BepInEx values. Every subsystem
    /// (hitboxes, AI targeting, biting, the Y-menu commands) reads this instead of the individual settings, so they cannot
    /// disagree: immortality is simply "combat is off", and nothing combat-related survives CombatMode = false.
    /// </summary>
    internal struct DogRules
    {
        public bool Combat;
        public bool Immortal;
        public bool CanBeTargeted;
        public bool CanAttack;      // explicit "Over There" orders
        public bool AutoEngage;     // picks its own targets (Defensive / Aggressive)
        public Aggression Aggression;
        public float EngageDistance, BitesToKill, BossBitesToKill, Health, BiteCooldown;

        public const float DefaultHealth = 300f, DefaultBites = 2.5f, DefaultBossBites = 4f, DefaultEngage = 25f, DefaultCooldown = 1.5f;

        // How much of its health a downed dog gets back when it's revived; another treatment does the rest.
        public const float RevivePercent = 35f;

        // Speed with a load in its jacket: full speed up to the limit, then slower in proportion, never below half. No limit at 0.
        public static float CarrySpeed(float load, float limit) => limit <= 0 || load <= limit ? 1f : Math.Max(.5f, limit / load);

        public static DogRules Resolve(bool combatMode, Aggression aggression,
                                       float engageDistance, float bitesToKill, float bossBitesToKill, float health, bool inRaid,
                                       float biteCooldown = DefaultCooldown, bool godMode = false)
        {
            // The hideout never has combat, whatever the setting says.
            bool combat = combatMode && inRaid;
            var rules = new DogRules
            {
                Combat = combat,
                // God mode: it fights, and is shot at, but nothing hurts it.
                Immortal = !combat || godMode,
                CanBeTargeted = combat,
                Aggression = combat ? aggression : Aggression.Passive,
                EngageDistance = Sane(engageDistance, 5, 60, DefaultEngage),
                BitesToKill = Sane(bitesToKill, 1, 10, DefaultBites),
                BossBitesToKill = Sane(bossBitesToKill, 1, 20, DefaultBossBites),
                // Always finite and above zero, so a dog in combat mode can always be killed.
                Health = Sane(health, 1, 1000, DefaultHealth),
                BiteCooldown = Sane(biteCooldown, .8f, 5, DefaultCooldown)
            };
            // Every mode obeys an explicit order; Passive just never starts a fight on its own.
            rules.CanAttack = combat;
            rules.AutoEngage = combat && rules.Aggression != Aggression.Passive;
            return rules;
        }

        // How many bites one enemy takes, rolled once for it: a whole number as it is, and a fraction a mix of the two
        // either side (2.5: two bites for half of them, three for the rest).
        public static int Bites(float setting, float roll)
        {
            int whole = (int)Math.Floor(setting);
            return Math.Max(1, whole + (roll < setting - whole ? 1 : 0));
        }

        // Damage per bite to the head, so that exactly that many bites kill it (a little over, against rounding).
        public static float ThroatBite(float headMaximum, int bites) => Math.Max(1f, headMaximum) / Math.Max(1, bites) + .01f;

        // Why a wheel command is greyed out, or null when it can be given. Come Here and Sit are always available.
        public string Unavailable(DogOrder order, bool hideout)
        {
            switch (order)
            {
                case DogOrder.OverThere:
                    // Without combat mode it sends the dog to where you aim, to wait there.
                    return hideout ? "Raid only" : null;
                case DogOrder.GoToBed:
                    return hideout ? null : "Hideout only";
                case DogOrder.Search:
                case DogOrder.FetchMeds:
                case DogOrder.FetchFood:
                    return "No longer a command";   // the loot search and fetching were taken out in 0.30
                default:
                    return null;
            }
        }

        private static float Sane(float value, float min, float max, float fallback)
            => float.IsNaN(value) || float.IsInfinity(value) ? fallback : Math.Max(min, Math.Min(max, value));
    }

    /// <summary>What a K9 veterinary kit does for the dog: a full kit its whole health, a part-used one its share.</summary>
    internal static class VetMath
    {
        // At a kennel with a veterinary station the kit goes half as far again.
        public const float StationBonus = 1.5f;

        // left and max are the kit's resource, wanted the percent of its health the dog is missing. Only what the dog
        // needs is used; lastOfIt when nothing worth keeping would remain (the kit goes).
        public static void Portion(float left, float max, float wanted, float multiplier, out float gives, out float use, out bool lastOfIt)
        {
            gives = use = 0; lastOfIt = false;
            if (left <= 0 || max <= 0 || wanted <= 0 || multiplier <= 0) return;
            float holds = left / max * 100 * multiplier;
            gives = Math.Min(wanted, holds);
            use = Math.Min(left, (float)Math.Ceiling(gives / multiplier / 100 * max));
            lastOfIt = left - use < 1;
        }
    }

    /// <summary>When Auto goes straight in. It holds to what it's doing near the line, so it doesn't flick between the two.</summary>
    internal static class ApproachRule
    {
        // Rushing, it gives up only once the target is this much further off than it started rushing at.
        public const float GiveWay = 10f;

        public static bool GoDirect(float distance, float rushWithin, bool rushingNow) => distance <= (rushingNow ? rushWithin + GiveWay : rushWithin);
    }

    /// <summary>
    /// What the dog needs to know from other mods, asked only when they're installed and through their public API (no
    /// reference to them, so the dog works the same without them).
    ///  - ORBIT (squad AI): bots it has put to sleep far from you ("dormant") aren't there to be hunted or bitten.
    /// AI mods that work through the bots' brains need nothing here: the dog's bot layer sits above their combat layers and
    /// below their avoid-danger ones (see DogThreat). Fika has its own part, DogNet and K9Companion.Fika.
    /// </summary>
    internal static class ModCompat
    {
        private static Func<string, bool> orbitDormant;
        private static bool looked;

        internal static bool Dormant(string profileId)
        {
            if (!looked)
            {
                looked = true;
                try
                {
                    if (Chainloader.PluginInfos.TryGetValue("com.chazut.orbit", out var orbit) && orbit.Instance != null)
                    {
                        MethodInfo check = orbit.Instance.GetType().Assembly.GetType("Orbit.Api.OrbitTelemetry")?.GetMethod("IsBotDormant", new[] { typeof(string) });
                        if (check != null) orbitDormant = (Func<string, bool>)Delegate.CreateDelegate(typeof(Func<string, bool>), check);
                        Plugin.Log.LogInfo(orbitDormant != null ? "ORBIT found: the dog leaves its dormant bots alone." : "ORBIT found, but not its dormancy check; the dog goes by the bots' own state.");
                    }
                }
                catch (Exception e) { Plugin.Log.LogWarning("ORBIT's dormancy check couldn't be used: " + e.Message); }
            }
            if (orbitDormant == null || string.IsNullOrEmpty(profileId)) return false;
            try { return orbitDormant(profileId); }
            catch (Exception) { orbitDormant = null; return false; }
        }
    }

    internal static class DogNaming
    {
        internal static string Normalize(string value)
        {
            var result = new StringBuilder();
            foreach (char c in (value ?? "").Trim())
            {
                if (!char.IsControl(c) && !char.IsSurrogate(c)) result.Append(c);
                if (result.Length == 16) break;
            }
            return result.ToString().Trim();
        }
    }
}

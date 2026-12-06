using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace K9Companion
{
    /// <summary>
    /// For another mod that has several players in the same hideout (a shared hideout): each game sends its own hideout dog
    /// (<see cref="HideoutDog"/>) however it likes, and shows the others' with <see cref="ShowDog"/>, as another player's dog
    /// is shown in a Fika raid. The text is this mod's own and only means anything to another copy of it.
    /// </summary>
    public static class K9CompanionApi
    {
        private const char Sep = ';';
        private static readonly Dictionary<string, int> owners = new Dictionary<string, int>();
        // What each one was last dressed in, and when: dressed again only when that changes (or now and then, for a copy that's new).
        private static readonly Dictionary<int, (string Looks, float At)> dressed = new Dictionary<int, (string, float)>();

        /// <summary>
        /// Your hideout dog as another player's game needs it to show it: where it is, what it's doing and what it wears. Null
        /// when it isn't on screen in the hideout (none, in a raid, at the menu). A few hundred characters.
        /// </summary>
        public static string HideoutDog()
        {
            try
            {
                Companion dog = Companion.Current;
                if (dog == null || !dog.ShownInHideout) return null;
                DogState s = dog.StateNow();
                DogLooks l = dog.LooksNow();
                var c = CultureInfo.InvariantCulture;
                string F(float v) => v.ToString("0.###", c);
                string B(bool v) => v ? "1" : "0";
                string T(string v) => (v ?? "").Replace(Sep, ',');
                return string.Join(Sep.ToString(), "1",
                    F(s.Position.x), F(s.Position.y), F(s.Position.z), F(s.Yaw), F(s.Pitch), F(s.LookYaw), F(s.LookPitch), F(s.LayerWeight), F(s.Playback),
                    s.Clip.ToString(c), s.Layer.ToString(c), s.Starts.ToString(c),
                    B(s.Looping), B(s.Walking), B(s.Low), B(s.Resting), B(s.Dead),
                    T(l.Vest), T(l.Head), T(l.Collar), B(l.Camera), F(l.Scale), T(l.Breed), l.Coat.ToString(c));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Couldn't describe the hideout dog for another player's game: " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// Shows another player's hideout dog, as their game described it (<see cref="HideoutDog"/>), or moves it on. Keep calling it as
        /// new descriptions come; with none for a few seconds the dog goes. <paramref name="player"/> is anything that tells the players
        /// apart (a profile id).
        /// </summary>
        public static void ShowDog(string player, string dog)
        {
            if (string.IsNullOrEmpty(player) || string.IsNullOrEmpty(dog)) return;
            try
            {
                string[] p = dog.Split(Sep);
                if (p.Length < 25 || p[0] != "1") return;
                var c = CultureInfo.InvariantCulture;
                float F(int i) => float.Parse(p[i], NumberStyles.Float, c);
                bool B(int i) => p[i] == "1";
                string T(int i) => p[i].Length == 0 ? null : p[i];
                int owner = Owner(player);
                var state = new DogState
                {
                    Owner = owner, Position = new Vector3(F(1), F(2), F(3)), Yaw = F(4), Pitch = F(5), LookYaw = F(6), LookPitch = F(7), LayerWeight = F(8), Playback = F(9),
                    Clip = short.Parse(p[10], c), Layer = short.Parse(p[11], c), Starts = byte.Parse(p[12], c),
                    Looping = B(13), Walking = B(14), Low = B(15), Resting = B(16), Dead = B(17), Targetable = false,
                };
                var looks = new DogLooks { Owner = owner, Vest = T(18), Head = T(19), Collar = T(20), Camera = B(21), Scale = F(22), Breed = T(23), Coat = int.Parse(p[24], c) };
                DogNet.Received(state);
                string worn = string.Join(Sep.ToString(), p, 18, 7);
                if (!dressed.TryGetValue(owner, out var was) || was.Looks != worn || Time.time - was.At > 5f)
                {
                    DogNet.Received(looks);
                    dressed[owner] = (worn, Time.time);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Couldn't show another player's hideout dog: " + e.Message); }
        }

        /// <summary>Another player's dog, gone (they left the hideout).</summary>
        public static void ForgetDog(string player)
        {
            if (string.IsNullOrEmpty(player) || !owners.TryGetValue(player, out int owner)) return;
            dressed.Remove(owner);
            try { DogNet.Received(DogNote.Gone, owner, null, 0, default); }
            catch (Exception e) { Plugin.Log.LogWarning("Couldn't take another player's hideout dog away: " + e.Message); }
        }

        /// <summary>Every other player's dog, gone.</summary>
        public static void ForgetDogs()
        {
            foreach (string player in new List<string>(owners.Keys)) ForgetDog(player);
        }

        // A number for each player that's never a Fika player's (those are small and positive) nor -1 (no one).
        private static int Owner(string player)
        {
            if (owners.TryGetValue(player, out int known)) return known;
            int owner = -1000 - owners.Count;
            owners[player] = owner;
            return owner;
        }
    }
}

using System;
using System.Linq;
using EFT;
using EFT.Hideout;
using HarmonyLib;
using UnityEngine;

namespace K9Companion
{
    /// <summary>
    /// The hideout's screen, handed over by the game when it shows the hideout. Searching every loaded object for it every
    /// second or two, until you first went into the hideout, was a stutter in the main menu; before the screen has been
    /// shown there's nothing to find anyway. Without the hook (the game changed), the old slow look.
    /// </summary>
    internal static class HideoutScreenHook
    {
        private static HideoutScreenRear screen;
        private static bool hooked;
        private static float nextLook;

        internal static void Patch(Harmony harmony)
        {
            var show = AccessTools.GetDeclaredMethods(typeof(HideoutScreenRear))
                .FirstOrDefault(m => m.Name == "Show" && m.GetParameters().Length >= 2 && m.GetParameters()[1].ParameterType == typeof(HideoutPlayerOwner))
                ?? throw new MissingMethodException(nameof(HideoutScreenRear), "Show(AreaData[], HideoutPlayerOwner, ...)");
            harmony.Patch(show, prefix: new HarmonyMethod(typeof(HideoutScreenHook), nameof(Showing)));
            hooked = true;
        }

        private static void Showing(HideoutScreenRear __instance) => screen = __instance;

        /// <summary>The hideout's screen once the game has shown it (kept, switched off or not), or null.</summary>
        internal static HideoutScreenRear Screen
        {
            get
            {
                if (screen == null && !hooked && Time.unscaledTime >= nextLook)
                {
                    nextLook = Time.unscaledTime + 2f;
                    if (!(Comfort.Common.Singleton<GameWorld>.Instantiated && !(Comfort.Common.Singleton<GameWorld>.Instance is HideoutGameWorld)))
                        screen = UnityEngine.Object.FindObjectOfType<HideoutScreenRear>(true);
                }
                return screen;
            }
        }
    }
}

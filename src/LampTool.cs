// Friendly 45 Range: a tool for placing the night lamp by hand (3.8.13, Debug.LampTool).
using UnityEngine;
using Footlong;

namespace Friendly45Range
{
    /// <summary>On the night lamp. L: the lamp goes to the right hand. K: to the left hand. J: it points at the right
    /// hand. H: back to the built-in place. Each press saves the place and direction relative to the Vendo.</summary>
    internal sealed class F45LampTool : MonoBehaviour
    {
        internal LevelBuilder level;

        void Update()
        {
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb == null || level == null || level.PlacedVendo == null) return;
            bool toRight = kb.lKey.wasPressedThisFrame, toLeft = kb.kKey.wasPressedThisFrame, aim = kb.jKey.wasPressedThisFrame, home = kb.hKey.wasPressedThisFrame;
            if (!toRight && !toLeft && !aim && !home) return;
            var p = Singleton<Player>.I;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            if (home)
            {
                transform.SetPositionAndRotation(level.lampHome, level.lampHomeRot);
                Plugin.CfgNightLampOffset.Value = ""; Plugin.CfgNightLampAim.Value = "";
            }
            else
            {
                if (p == null) return;
                var hand = toLeft ? p.LeftHand : p.RightHand;
                if (hand == null) return;
                if (aim)
                {
                    Vector3 d = hand.position - transform.position;
                    if (d.sqrMagnitude < 1e-4f) return;
                    transform.rotation = Quaternion.LookRotation(d.normalized);
                    var a = level.PlacedVendo.InverseTransformDirection(transform.forward);
                    Plugin.CfgNightLampAim.Value = string.Format(ci, "{0:F3},{1:F3},{2:F3}", a.x, a.y, a.z);
                }
                else
                {
                    transform.position = hand.position;
                    var o = level.PlacedVendo.InverseTransformPoint(transform.position);
                    Plugin.CfgNightLampOffset.Value = string.Format(ci, "{0:F3},{1:F3},{2:F3}", o.x, o.y, o.z);
                }
            }
            level.ApplySavedLamp();
        }
    }
}

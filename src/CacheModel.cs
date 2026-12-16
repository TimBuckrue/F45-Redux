// F45-Redux for RETUBED: the cache the extractor writes (scene.json + binary files), as the plugin reads it.
// Field names follow scene.json exactly (Newtonsoft maps them by name).
using System.Collections.Generic;

namespace F45Redux
{
    public class Manifest
    {
        public int format;
        public string extractor;
        public bool complete;
        public string created;
        public long total_bytes;
        public Dictionary<string, ManifestFile> files;
    }

    public class ManifestFile
    {
        public long size;
        public string sha256;
    }

    public class SceneData
    {
        public int format;
        public string extractor;
        public Dictionary<string, LevelText> levels;
        public Dictionary<string, EnvData> environment;
        public PointsData points;
        public AmbienceData ambience;
        public List<TexInfo> textures;
        public List<MatInfo> materials;
        public List<MeshInfo> meshes;
        public List<RendInfo> renderers;
        public List<LodGroupInfo> lodgroups;
        public List<ColliderInfo> colliders;
        public List<BodyInfo> bodies;
        public List<PropInfo> props;          // H3VR's default vault props (rebuilt from the player's H3VR install)
        public List<ItemInfo> items;          // H3VR's vault items (guns, magazines, ammunition): H3VR2 stand-ins
        public BreakablesData breakables;     // format 4: H3VR's UberShatterable / SodaCan data, effects, sounds
    }

    public class BreakablesData
    {
        public List<ShatterInfo> shatter;
        public List<SodaInfo> soda;
        public List<FxInfo> fx;
        public List<SfxInfo> sfx;
        public List<BinInfo> bins;
        public List<SteelInfo> steel;                       // format 5: H3VR's ReactiveSteelTarget hit sounds
        public Dictionary<string, AudioSettings> pools;     // format 5: H3VR's pooled audio sources by FVRPooledAudioType
        public BlastInfo blast;                             // format 6: H3VR's frag-grenade radius damage
        public FlingerInfo flinger;                         // format 7: H3VR's clay thrower (ThingFlinger) and its panel
    }

    /// <summary>H3VR's ThingFlinger (tools/f45x/flinger.py): poses are x y z qx qy qz qw in the thrower's body (the
    /// muzzle's in the barrel's), the panel's objects in H3VR's order with their UI components</summary>
    public class FlingerInfo
    {
        public string prefab, firePool, beepPool;
        public FlingerPoint barrel, muzzle, scan, panelSound;
        public AudioEventInfo fire;
        public List<AudioEventInfo> beeps;
        public FlingerCanvas canvas;
        public List<FlingerNode> nodes;
        public List<FlingerSprite> sprites;
        public List<FlingerFont> fonts;
        public Dictionary<string, int> fields;
        public Dictionary<string, float[]> values;
    }

    public class FlingerPoint { public string node; public float[] pose, halfExtents; public int layers; }

    public class FlingerCanvas
    {
        public string node;
        public float[] pose, scale, size, pivot;
        public int renderMode;
        public float referencePixelsPerUnit = 100, dynamicPixelsPerUnit = 1;
    }

    public class FlingerNode
    {
        public string name;
        public int parent, layer;
        public bool active;
        public float[] anchorMin, anchorMax, anchoredPosition, sizeDelta, pivot, rot, scale;
        public float z;
        public FlingerImage image;
        public FlingerText text;
        public FlingerButton button;
        public FlingerPointable pointable;
        public float? pointTarget;
        public FlingerSet set;
    }

    public class FlingerImage { public int sprite = -1, type; public float[] color; public bool raycast, preserveAspect, fillCenter = true, enabled = true; }
    public class FlingerText
    {
        public string text;
        public int font = -1, size, style, align, hOverflow, vOverflow;
        public float lineSpacing = 1;
        public bool richText, raycast, enabled = true;
        public float[] color;
    }
    public class FlingerButton { public List<FlingerCall> calls; }
    /// <summary>a persistent call of H3VR's Button.onClick: the ThingFlinger's method (target "flinger") or a button set's
    /// SetSelectedButton (target: the set's node index), with its int argument</summary>
    public class FlingerCall { public string method; public int mode, arg; public object target; }
    public class FlingerPointable { public float[] unselected, selected; public int image = -1, text = -1; public float range; }
    public class FlingerSet
    {
        public float[] selectedColor, unselectedColor, highlightedColor;
        public bool pointable;
        public int[] buttons;
        public int selected;
    }
    public class FlingerSprite { public string name; public int texture; public float[] rect, border, pivot; public float ppu = 100; }
    public class FlingerFont { public string name, file, family; public long bytes; }

    public class BlastInfo
    {
        public string name;
        public float radius, max, outdoorFactor = 0.5f;
        public float[][] curve;
        public bool usesBlockers;
        public int shrapnel;
        public float[] shrapnelSpeed;
    }

    public class SteelInfo
    {
        public string body, node, pool;
        public AudioEventInfo audio;
        public float refire, maxForce;
        public bool forceJuice;
        public int maxHoles;
    }

    /// <summary>a Unity AudioSource's 3D settings as H3VR set them (custom rolloff curve over distance / maxDistance)</summary>
    public class AudioSettings
    {
        public float volume = 1, pitch = 1, minDistance = 1, maxDistance = 500, spread, spatial = 1, doppler;
        public int rolloff, priority = 128;
        public float[][] curve;
    }

    /// <summary>H3VR's Destructobin trigger box, in its body's space</summary>
    public class BinInfo
    {
        public string body, node;
        public bool trigger, enabled;
        public float[] pos, rot, scale, center, size;
    }

    /// <summary>one H3VR UberShatterable (fields as in FistVR.UberShatterable; nodes are prefab-relative paths)</summary>
    public class ShatterInfo
    {
        public int index;
        public string body, node, core, collider, enableOnDie;
        public bool ownsBody, colliderDisable, applyForce, applyDirectional, applyNoised, decals, hasObject;
        public float[] integrity, mults, cutoffs, melee, noise, meleePassRange, pose;   // pose: x y z qx qy qz qw in the body
        public List<string> shards, nonKinematic;
        public int[] passthrough;
        public List<SpawnInfo> spawn;
        public AudioEventInfo audio;
        public int joints, reparent;
    }

    public class SpawnInfo { public int fx, rot; public string point; public float[] pose; }
    public class AudioEventInfo { public int[] clips; public float[] volume, pitch; }

    public class SodaInfo
    {
        public string body;
        public Dictionary<string, string> nodes;
        public int spray = -1, rupture = -1, explosion = -1;
        public float maxSodaForce, maxSprayForce;
    }

    public class FxInfo
    {
        public int id;
        public string name;
        public List<FxSystem> systems;
        public FxAudio audio;
        public float? killAfter;
    }

    public class FxSystem
    {
        public string node;
        public float[] pos, rot, scale;
        public float duration, simulationSpeed = 1;
        public bool looping, prewarm, playOnAwake, worldSpace;
        public int scalingMode;
        public Newtonsoft.Json.Linq.JObject startDelay;
        public Dictionary<string, Newtonsoft.Json.Linq.JObject> modules;
        public FxRenderer renderer;
    }

    public class FxRenderer
    {
        public int mode, sortMode, alignment, material = -1, texture = -1;
        public float minSize, maxSize, lengthScale, velocityScale, cameraVelocityScale, normalDirection, sortingFudge, tintScale = 1, softFactor;
        public string shader, materialName, blend;
        public float[] st, tint;
        public int[] meshes;
    }

    public class FxAudio : AudioSettings
    {
        public int clip = -1;
        public bool loop, playOnAwake;
        public float[] randomPitch;
    }

    public class SfxInfo { public int id; public string name, file; public float length; public long bytes; }

    public class PropInfo
    {
        public string id, prefab, behavior, path;
        public int mask, shards;
        public float[] pos;
        public bool kinematic, pickup;
        public Dictionary<string, string> flags;
        public string displayName, itemId;    // format 7: H3VR's FVRObject DisplayName / ItemID (the thrower's scan label)
    }

    public class ItemInfo
    {
        public string id, type;
        public float[] pos, forward, up;
        public int mask;
        public int[] rounds, chambers;        // H3VR FireArmRoundClass values (LoadedRoundsInMag / InChambers)
    }

    public class LevelText
    {
        public string def_name, name, kind, description, thumbnail;
        public int width, height;
    }

    public class TexInfo
    {
        public int id;
        public string file, name, format, convert;
        public int width, height, unity_format, mips;
        public bool linear;
        public long bytes;
    }

    public class MatInfo
    {
        public int id;
        public string name, shader, template, notes, kind;
        public int @base = -1, normal = -1, pbr = -1;
        public float[] st, color, orm, emission;
        public float bump = 1f, cutoff = 0.5f, emissionIntensity;
        public int cull = 2;
        public bool fallback;
        // ground: a tiling detail map (high-pass of H3VR's own layer texture, neutral at 0.5) over the baked base
        public int detail = -1, emissionMap = -1;
        public int queue;                     // layered ground: overlay order above the alpha-test queue
        public bool vertexTint;               // ground: vertex colors carry H3VR's blend relative to the layer
        public float[] detailSt;
        public float detailScale = 2f;
        public bool detailUV1;
        public bool specOff;                  // 3.7: H3VR's material had _SPECULARHIGHLIGHTS_OFF and _GLOSSYREFLECTIONS_OFF
    }

    public class MeshInfo
    {
        public int id;
        public string name, sha1;
        public long off;
        public int len, v, i, flags;
        public int[][] sub;
        public float[] bounds;
        public bool collision;
        public bool wind;                     // format 8: H3VR's tree colors (the wind mask), kept in the cache, not put on the mesh
    }

    public class RendInfo
    {
        public int id;
        public string name, path, space, primitive, body_path, node;
        public bool hidden;
        public int mesh = -1, layer, mask, tris;
        public int[] mats;
        public int[] lod;
        public float[] pos, rot, scale;
    }

    public class LodGroupInfo
    {
        public int id, fade, mask;
        public string path;
        public float[] pos, rot, scale, @ref;
        public float size;
        public List<LodInfo> lods;
    }

    public class LodInfo
    {
        public float h;
        public int[] renderers;
    }

    public class ColliderInfo
    {
        public int id, layer, mask, mesh = -1, direction = 1;
        public string type, path, surface, body_path, node;
        public string[] pmat;
        public bool convex;
        public float[] pos, rot, scale, center, size;
        public float radius, height;
    }

    public class BodyInfo
    {
        public int id, interpolate, constraints, collision, layer, mask;
        public string path, name;
        public float[] pos, rot, scale;
        public float mass, drag, angularDrag;
        public bool gravity;
        public List<JointInfo> joints;
        // vault props: kinematic (static furniture), what a bullet does (shatter | release), shard bodies
        public bool kinematic, prop, pickup, kinematicLocked;
        public string onHit, shardOf;
        public List<string> shards;
    }

    public class JointInfo
    {
        public string type, connected, connectedStaticPath;
        public float[] anchor, axis, connectedAnchor, connectedWorld, swingAxis;
        public bool autoConnected, enableCollision, preprocessing;
        public float breakForce = -1, breakTorque = -1, massScale = 1, connectedMassScale = 1;
        public LimitInfo LowTwistLimit, HighTwistLimit, Swing1Limit, Swing2Limit;
        public SpringInfo TwistLimitSpring, SwingLimitSpring;
        public ProjectionInfo projection;
    }

    public class LimitInfo { public float limit, bounciness, contactDistance; }
    public class SpringInfo { public float spring, damper; }
    public class ProjectionInfo { public bool enabled; public float distance, angle; }

    public class EnvData
    {
        public FogData fog;
        public AmbientData ambient;
        public ReflData reflection;
        public List<LightData> lights;
        public SkyData skybox;
    }

    public class FogData { public bool on; public int mode; public float[] color; public float density, start, end; }

    public class AmbientData
    {
        public int mode;
        public float[] sky, equator, ground, probe;
        public float intensity;
    }

    public class ReflData { public int mode, bounces, size, mips; public float intensity; public string file, format, name; }

    public class LightData
    {
        public string name, type;
        public float[] color, pos, rot, forward;
        public float intensity, range, spotAngle;
        public int shadows;
        public bool cookie;
    }

    public class SkyData
    {
        public string material, source_shader, file, format;
        public float rotation, exposure;
        public float[] tint;
        public int size, mips;
        public bool from_six;
    }

    public class PointsData
    {
        public PoseData spawn, kiosk;
        public List<TargetPoint> targets;
    }

    public class PoseData
    {
        public float[] pos, rot, forward, bounds;
        public float yaw;
        public string path;
    }

    public class TargetPoint { public string name; public float[] pos; }

    public class AmbienceData
    {
        public string file, clip;
        public float volume, length;
        public bool loop;
        public int frequency, channels;
        public long bytes;
    }
}

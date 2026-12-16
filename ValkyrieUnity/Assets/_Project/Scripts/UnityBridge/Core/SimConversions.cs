using UnityEngine;
using Valkyrie.Simulation.Core;

namespace Valkyrie.UnityBridge.Core
{
    public static class SimConversions
    {
        public static Vector3 ToUnity(this SimVec3 v) => new Vector3(v.X, v.Y, v.Z);
        public static SimVec3 ToSim(this Vector3 v) => new SimVec3(v.x, v.y, v.z);
    }

    /// <summary>
    /// Creates URP-safe greybox materials dynamically so whitebox meshes never turn magenta in Unity 6 URP.
    /// </summary>
    public static class GreyboxMaterialUtil
    {
        private static Shader _litShader;
        private static Shader _unlitShader;

        private static Shader GetLitShader()
        {
            if (_litShader == null)
            {
                _litShader = Shader.Find("Universal Render Pipeline/Lit")
                    ?? Shader.Find("Standard")
                    ?? Shader.Find("Sprites/Default");
            }
            return _litShader;
        }

        private static Shader GetUnlitShader()
        {
            if (_unlitShader == null)
            {
                _unlitShader = Shader.Find("Universal Render Pipeline/Unlit")
                    ?? Shader.Find("Unlit/Color")
                    ?? Shader.Find("Sprites/Default");
            }
            return _unlitShader;
        }

        public static Material CreateLit(Color color, float smoothness = 0.25f)
        {
            var mat = new Material(GetLitShader());
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            return mat;
        }

        public static Material CreateTransparentUnlit(Color color)
        {
            var mat = new Material(GetUnlitShader());
            if (mat.HasProperty("_Surface"))
            {
                mat.SetFloat("_Surface", 1f); // Transparent in URP
                mat.SetFloat("_Blend", 0f);
                mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                mat.SetInt("_ZWrite", 0);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            }
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
            return mat;
        }

        public static Material CreateLineMaterial()
        {
            var shader = Shader.Find("Sprites/Default") ?? GetUnlitShader();
            var mat = new Material(shader);
            return mat;
        }

        public static Font GetCjkReadableFont(int size = 16)
        {
            Font f = Font.CreateDynamicFontFromOSFont(
                new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "PingFang SC", "Arial" },
                size);
            if (f == null)
            {
                f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            }
            return f;
        }
    }
}

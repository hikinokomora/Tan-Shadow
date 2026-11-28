using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace TanShadow.Spring
{
    [Serializable]
    public sealed class SpringHuePass : CustomPass
    {
        [SerializeField] Shader hueShader;
        [SerializeField] SpringEnvironmentStyle style;
        Material material;
        RTHandle source;

        public void Configure(SpringEnvironmentStyle controls, Shader shader)
        {
            style = controls;
            hueShader = shader;
        }

        protected override void Setup(ScriptableRenderContext context, CommandBuffer cmd)
        {
            if (!hueShader) return;
            material = CoreUtils.CreateEngineMaterial(hueShader);
            source = RTHandles.Alloc(Vector2.one, TextureXR.slices, dimension: TextureXR.dimension,
                colorFormat: GraphicsFormat.R16G16B16A16_SFloat, useDynamicScale: true, name: "Spring color before hue grading");
        }

        protected override void Execute(CustomPassContext ctx)
        {
            var camera = ctx.hdCamera.camera;
            if (!material || !style || !style.isActiveAndEnabled ||
                UnityEngine.SceneManagement.SceneManager.GetActiveScene() != style.gameObject.scene)
                return;
            if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView)
                return;
            HDUtils.BlitCameraTexture(ctx.cmd, ctx.cameraColorBuffer, source);
            ctx.propertyBlock.SetTexture("_SpringHueSource", source);
            HDUtils.DrawFullScreen(ctx.cmd, material, ctx.cameraColorBuffer, ctx.propertyBlock);
        }

        protected override void Cleanup()
        {
            source?.Release();
            CoreUtils.Destroy(material);
        }
    }
}

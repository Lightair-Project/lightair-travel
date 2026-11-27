using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace LightairTravel
{
    /// <summary>
    /// The painted look as a URP render pass: Kuwahara, then ink edges and canvas grain, after
    /// the opaque world and sky and before transparent effects. Enqueued from script for the travel
    /// camera only, so no renderer asset needs changing.
    /// </summary>
    public sealed class PainterlyPass : ScriptableRenderPass
    {
        static readonly int SrcTexel = Shader.PropertyToID("_SrcTexel");
        static readonly int Radius = Shader.PropertyToID("_Radius");

        readonly Material material;
        readonly float baseRadius;

        public PainterlyPass(Material material, float baseRadius)
        {
            this.material = material;
            this.baseRadius = baseRadius;
            // Paint the solid world and sky; effects drawn after (particles, trails, glow, the
            // tunnel) stay crisp on top.
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            requiresIntermediateTexture = true;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            if (resources.isActiveTargetBackBuffer)
                return;

            TextureHandle source = resources.activeColorTexture;
            TextureDesc desc = renderGraph.GetTextureDesc(source);
            desc.clearBuffer = false;

            // Keep the brush size the same on screen at any resolution.
            float radius = Mathf.Clamp(Mathf.Round(baseRadius * desc.height / 1080f), 1f, 10f);
            material.SetFloat(Radius, radius);
            material.SetVector(SrcTexel, new Vector4(1f / desc.width, 1f / desc.height, desc.width, desc.height));

            desc.name = "Travel painted";
            TextureHandle painted = renderGraph.CreateTexture(desc);
            renderGraph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(source, painted, material, 0), "Travel Kuwahara");

            desc.name = "Travel inked";
            TextureHandle inked = renderGraph.CreateTexture(desc);
            renderGraph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(painted, inked, material, 1), "Travel ink");

            resources.cameraColor = inked;
        }
    }
}

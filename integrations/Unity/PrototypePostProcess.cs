using UnityEngine;

namespace DeathWish.Client
{
    /// <summary>
    /// Screen finish for the built-in pipeline: soft bloom, contrast and saturation grading, and a light vignette.
    /// Add it to the scene camera and call <see cref="Initialize"/> with the PrototypePost shader before the first frame.
    /// Unity calls OnRenderImage on the main thread; values can be tuned in the Inspector during Play mode.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public sealed class PrototypePostProcess : MonoBehaviour
    {
        private const int PREFILTER_PASS = 0;
        private const int DOWNSAMPLE_PASS = 1;
        private const int UPSAMPLE_PASS = 2;
        private const int COMPOSITE_PASS = 3;
        private const int MAX_BLOOM_LEVELS = 6;
        private const int MIN_BLOOM_SIZE_PIXELS = 8;

        private static readonly int ThresholdId = Shader.PropertyToID("_Threshold");
        private static readonly int SoftKneeId = Shader.PropertyToID("_SoftKnee");
        private static readonly int IntensityId = Shader.PropertyToID("_Intensity");
        private static readonly int ContrastId = Shader.PropertyToID("_Contrast");
        private static readonly int SaturationId = Shader.PropertyToID("_Saturation");
        private static readonly int VignetteId = Shader.PropertyToID("_Vignette");
        private static readonly int BloomTextureId = Shader.PropertyToID("_BloomTex");

        [SerializeField, Range(0f, 1f)] private float _bloomThreshold = 1f;
        [SerializeField, Range(0f, 1f)] private float _bloomSoftKnee = 0.708f;
        [SerializeField, Range(0f, 2f)] private float _bloomIntensity = 0.234f;
        [SerializeField, Range(0.5f, 1.5f)] private float _contrast = 0.843f;
        [SerializeField, Range(0f, 2f)] private float _saturation = 1.416f;
        [SerializeField, Range(0f, 1f)] private float _vignette = 0.356f;

        private readonly RenderTexture[] _levels = new RenderTexture[MAX_BLOOM_LEVELS];
        private Material _material;

        /// <summary>Creates the effect material owned by this component. Calling again replaces it.</summary>
        public void Initialize(Shader shader)
        {
            if (_material != null)
            {
                Destroy(_material);
            }
            _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            if (_material == null)
            {
                Graphics.Blit(source, destination);
                return;
            }

            _material.SetFloat(ThresholdId, _bloomThreshold);
            _material.SetFloat(SoftKneeId, _bloomSoftKnee);
            _material.SetFloat(IntensityId, _bloomIntensity);
            _material.SetFloat(ContrastId, _contrast);
            _material.SetFloat(SaturationId, _saturation);
            _material.SetFloat(VignetteId, _vignette);

            // Bloom: prefilter at half size, blur down a mip chain, then add each level back up.
            int width = source.width / 2;
            int height = source.height / 2;
            RenderTexture current = RenderTexture.GetTemporary(width, height, 0, source.format);
            Graphics.Blit(source, current, _material, PREFILTER_PASS);
            _levels[0] = current;
            int levelCount = 1;
            while (levelCount < MAX_BLOOM_LEVELS)
            {
                width /= 2;
                height /= 2;
                if (width < MIN_BLOOM_SIZE_PIXELS || height < MIN_BLOOM_SIZE_PIXELS)
                {
                    break;
                }
                RenderTexture next = RenderTexture.GetTemporary(width, height, 0, source.format);
                Graphics.Blit(current, next, _material, DOWNSAMPLE_PASS);
                _levels[levelCount++] = next;
                current = next;
            }
            for (int level = levelCount - 2; level >= 0; level--)
            {
                // The upsample pass blends additively into the larger level.
                Graphics.Blit(current, _levels[level], _material, UPSAMPLE_PASS);
                current = _levels[level];
            }

            _material.SetTexture(BloomTextureId, current);
            Graphics.Blit(source, destination, _material, COMPOSITE_PASS);
            for (int level = 0; level < levelCount; level++)
            {
                RenderTexture.ReleaseTemporary(_levels[level]);
                _levels[level] = null;
            }
        }

        private void OnDestroy()
        {
            if (_material != null)
            {
                Destroy(_material);
            }
        }
    }
}

using System;
using UnityEngine;
using UnityEngine.UI;

namespace Shapelayer.Pixelate
{
    /// <summary>
    /// Renders the scene into a low-resolution <see cref="RenderTexture"/>, then
    /// upscales the result to fill the screen using a fullscreen <see cref="RawImage"/>
    /// on a generated overlay Canvas.
    /// <para>
    /// Attach this component to a Camera to enable pixel-art style rendering.
    /// No external dependencies are required; everything is built on top of
    /// Unity's built-in rendering and uGUI systems.
    /// </para>
    /// <para>
    /// Rendering pipeline: <c>Camera → low-res RenderTexture → RawImage (overlay Canvas) → display</c>
    /// </para>
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Camera))]
    public sealed class PixelCamera : MonoBehaviour
    {
        /// <summary>
        /// Determines how the internal render resolution is derived from the
        /// current screen size.
        /// </summary>
        public enum PixelScaleMode
        {
            /// <summary>
            /// The vertical resolution is fixed to <see cref="targetVerticalResolution"/>
            /// regardless of window size. Pixels grow larger as the window grows.
            /// Recommended for a consistent dot-art look.
            /// </summary>
            FixedVerticalResolution,

            /// <summary>
            /// The internal resolution is derived by dividing the current screen
            /// size by <see cref="screenPixelScale"/>. Resolution changes with the
            /// window size.
            /// </summary>
            PixelPerfectScale
        }

        /// <summary>
        /// Controls whether and how a 1-pixel edge outline is drawn over the
        /// upscaled pixel image. The outline is computed in screen-space from
        /// luminance differences between neighbouring pixels.
        /// </summary>
        public enum OutlineMode
        {
            /// <summary>No outline is applied.</summary>
            None,

            /// <summary>
            /// Edges are replaced with solid black (<c>rgb(0,0,0)</c>).
            /// Produces a strong toon/comic look.
            /// </summary>
            StrongBlack,

            /// <summary>
            /// Edges are darkened by <see cref="softOutlineStrength"/> instead of
            /// replaced, preserving some of the original colour.
            /// Produces a subtle, natural-looking contour.
            /// </summary>
            SoftDark
        }

        // Shader keyword strings that match the #pragma shader_feature_local
        // declarations in PixelOutline.shader.
        private const string KwOutlineNone   = "_OUTLINE_NONE";
        private const string KwOutlineStrong = "_OUTLINE_STRONG";
        private const string KwOutlineSoft   = "_OUTLINE_SOFT";

        private const string ShaderName  = "Hidden/PixelOutline";
        private const string CanvasName  = "Pixel Render Canvas (Generated)";
        private const string DisplayCamName = "Pixel Display Camera (Generated)";

        // ------------------------------------------------------------------ //
        // Serialised fields
        // ------------------------------------------------------------------ //

        [Header("Pixel Resolution")]

        [Tooltip("How the internal render resolution is calculated.\n\n" +
                 "• Fixed Vertical Resolution – locks the vertical pixel count; " +
                 "pixels grow as the window gets larger.\n" +
                 "• Pixel Perfect Scale – divides the screen resolution by " +
                 "Screen Pixel Scale; resolution tracks the window size.")]
        [SerializeField] private PixelScaleMode scaleMode = PixelScaleMode.FixedVerticalResolution;

        [Tooltip("Target vertical pixel count used in Fixed Vertical Resolution mode.\n" +
                 "Recommended values: 144, 180, 240, 270, 360.\n" +
                 "Clamped between Min and Max Vertical Resolution at runtime.")]
        [SerializeField] private int targetVerticalResolution = 180;

        [Tooltip("Divisor applied to the screen height in Pixel Perfect Scale mode.\n" +
                 "Example: screen 1080 ÷ scale 4 = 270 internal vertical pixels.")]
        [SerializeField] private int screenPixelScale = 4;

        [Tooltip("Minimum allowed vertical pixel count. " +
                 "Prevents the render texture from becoming too small on very small windows.")]
        [SerializeField] private int minVerticalResolution = 120;

        [Tooltip("Maximum allowed vertical pixel count. " +
                 "Prevents excessive memory use on very large windows.")]
        [SerializeField] private int maxVerticalResolution = 720;

        [Header("Aspect Ratio")]

        [Tooltip("When enabled, the output image preserves the pixel aspect ratio " +
                 "by letterboxing or pillarboxing the display.  " +
                 "When disabled, the image stretches to fill the entire screen.")]
        [SerializeField] private bool keepAspectRatio = true;

        [Tooltip("When enabled, the aspect ratio is derived from the current screen " +
                 "dimensions, so the pixel grid always fills the window edge-to-edge.\n" +
                 "When disabled, Target Aspect is used instead, which may produce " +
                 "letterboxing/pillarboxing on mismatched displays.")]
        [SerializeField] private bool useScreenAspect = true;

        [Tooltip("Fixed aspect ratio (width ÷ height) used when Use Screen Aspect is disabled.\n" +
                 "Example: 1.777… ≈ 16:9,  1.333… ≈ 4:3.")]
        [SerializeField] private float targetAspect = 16f / 9f;

        [Header("Filtering")]

        [Tooltip("Use Point (nearest-neighbour) filtering when upscaling the pixel image.\n" +
                 "Enable for a crisp, blocky pixel-art appearance.\n" +
                 "Disable for a softer, bilinear-interpolated look.")]
        [SerializeField] private bool pointFiltering = true;

        [Header("Outline")]

        [Tooltip("Selects the 1-pixel outline style drawn over the final image.\n\n" +
                 "• None – no outline.\n" +
                 "• Strong Black – replaces edge pixels with solid black.\n" +
                 "• Soft Dark – darkens edge pixels by Soft Outline Strength.")]
        [SerializeField] private OutlineMode outlineMode = OutlineMode.None;

        [Tooltip("Minimum luminance difference between a pixel and its neighbours " +
                 "required to classify that pixel as an edge.\n" +
                 "Lower values detect more edges (including texture detail); " +
                 "higher values detect only strong silhouette boundaries.\n" +
                 "Typical range: 0.08 – 0.20.")]
        [SerializeField, Range(0.01f, 1f)] private float outlineThreshold = 0.12f;

        [Tooltip("Darkening factor applied to edge pixels in Soft Dark mode.\n" +
                 "0 = no darkening, 1 = fully black.\n" +
                 "Typical range: 0.40 – 0.65.")]
        [SerializeField, Range(0f, 1f)] private float softOutlineStrength = 0.55f;

        [Header("Runtime Info")]

        [Tooltip("Current internal render width in pixels. Read-only; updated at runtime.")]
        [SerializeField] private int currentWidth;

        [Tooltip("Current internal render height in pixels. Read-only; updated at runtime.")]
        [SerializeField] private int currentHeight;

        // ------------------------------------------------------------------ //
        // Private state
        // ------------------------------------------------------------------ //

        /// <summary>The camera this component is attached to.</summary>
        private Camera targetCamera;

        /// <summary>
        /// Minimal dummy camera whose <c>targetTexture</c> is <c>null</c>.
        /// Required to prevent the "No cameras rendering" warning that Unity
        /// emits when every camera in the scene renders to a RenderTexture.
        /// </summary>
        private Camera displayCamera;

        /// <summary>Low-resolution render target that <see cref="targetCamera"/> writes into.</summary>
        private RenderTexture renderTexture;

        /// <summary>Auto-generated overlay Canvas that hosts the output RawImage.</summary>
        private Canvas outputCanvas;

        /// <summary>Fullscreen RawImage that upscales <see cref="renderTexture"/> to the display.</summary>
        private RawImage outputImage;

        /// <summary>
        /// Instance of the outline material created from
        /// <c>Hidden/PixelOutline</c>. Null when the shader is missing.
        /// </summary>
        private Material outputMaterial;

        // --- Dirty tracking: render target ---
        private int lastScreenWidth;
        private int lastScreenHeight;
        private int lastTargetVerticalResolution;
        private int lastScreenPixelScale;
        private int lastMinVerticalResolution;
        private int lastMaxVerticalResolution;
        private PixelScaleMode lastScaleMode;
        private bool lastUseScreenAspect;
        private float lastTargetAspect;
        private bool lastPointFiltering;

        // --- Dirty tracking: material ---
        private OutlineMode lastOutlineMode;
        private float lastOutlineThreshold;
        private float lastSoftOutlineStrength;
        private bool materialDirty;

        // --- Dirty tracking: output rect ---
        private bool lastKeepAspectRatio;
        private bool rectDirty;

        // ------------------------------------------------------------------ //
        // MonoBehaviour lifecycle
        // ------------------------------------------------------------------ //

        private void Awake()
        {
            targetCamera = GetComponent<Camera>();
            CreateDisplayCamera();
            CreateCanvasOutput();
            RebuildRenderTarget();
            materialDirty = true;
            rectDirty = true;
            ApplyMaterialIfDirty();
            UpdateRectIfDirty();
        }

        private void Update()
        {
            // Rebuild the RenderTexture if anything that affects its size or
            // filter mode has changed (window resize, inspector edits, etc.).
            if (NeedsRenderTargetRebuild())
            {
                RebuildRenderTarget();
                materialDirty = true;
                rectDirty = true;
            }

            if (NeedsMaterialUpdate())
            {
                materialDirty = true;
            }

            if (NeedsRectUpdate())
            {
                rectDirty = true;
            }

            ApplyMaterialIfDirty();
            UpdateRectIfDirty();
        }

        private void OnValidate()
        {
            targetVerticalResolution = Mathf.Max(1, targetVerticalResolution);
            screenPixelScale         = Mathf.Max(1, screenPixelScale);
            minVerticalResolution    = Mathf.Max(1, minVerticalResolution);
            maxVerticalResolution    = Mathf.Max(minVerticalResolution, maxVerticalResolution);
            targetAspect             = Mathf.Max(0.01f, targetAspect);
        }

        private void OnDestroy()
        {
            if (targetCamera != null)
            {
                targetCamera.targetTexture = null;
            }

            if (renderTexture != null)
            {
                renderTexture.Release();
                Destroy(renderTexture);
            }

            if (outputMaterial != null)
            {
                Destroy(outputMaterial);
            }

            if (outputCanvas != null)
            {
                Destroy(outputCanvas.gameObject);
            }

            if (displayCamera != null)
            {
                Destroy(displayCamera.gameObject);
            }
        }

        // ------------------------------------------------------------------ //
        // Dirty checks
        // ------------------------------------------------------------------ //

        /// <summary>
        /// Returns <c>true</c> when any property that determines the render
        /// texture dimensions or filter mode has changed since the last rebuild.
        /// </summary>
        private bool NeedsRenderTargetRebuild()
        {
            return Screen.width  != lastScreenWidth
                || Screen.height != lastScreenHeight
                || targetVerticalResolution != lastTargetVerticalResolution
                || screenPixelScale         != lastScreenPixelScale
                || minVerticalResolution    != lastMinVerticalResolution
                || maxVerticalResolution    != lastMaxVerticalResolution
                || scaleMode       != lastScaleMode
                || useScreenAspect != lastUseScreenAspect
                || !Mathf.Approximately(targetAspect, lastTargetAspect)
                || pointFiltering != lastPointFiltering;
        }

        /// <summary>
        /// Returns <c>true</c> when any outline-related property has changed
        /// since the material was last uploaded to the GPU.
        /// </summary>
        private bool NeedsMaterialUpdate()
        {
            return outlineMode != lastOutlineMode
                || !Mathf.Approximately(outlineThreshold,    lastOutlineThreshold)
                || !Mathf.Approximately(softOutlineStrength, lastSoftOutlineStrength);
        }

        /// <summary>
        /// Returns <c>true</c> when <see cref="keepAspectRatio"/> has been
        /// toggled and the output rect needs recalculating.
        /// </summary>
        private bool NeedsRectUpdate()
        {
            return keepAspectRatio != lastKeepAspectRatio;
        }

        // ------------------------------------------------------------------ //
        // Initialisation helpers
        // ------------------------------------------------------------------ //

        /// <summary>
        /// Creates a lightweight dummy camera whose <c>targetTexture</c> is
        /// <c>null</c> so it writes to the display backbuffer.
        /// <para>
        /// Unity fires the "No cameras rendering" warning whenever every active
        /// camera targets a <see cref="RenderTexture"/>. This camera has
        /// <c>cullingMask = 0</c> so it renders zero geometry, but its presence
        /// satisfies Unity's backbuffer-check and silences the warning.
        /// </para>
        /// </summary>
        private void CreateDisplayCamera()
        {
            var go = new GameObject(DisplayCamName);
            displayCamera = go.AddComponent<Camera>();
            displayCamera.cullingMask        = 0;
            displayCamera.clearFlags         = CameraClearFlags.Nothing;
            displayCamera.depth              = targetCamera.depth - 1f;
            displayCamera.targetTexture      = null;
            displayCamera.useOcclusionCulling = false;
            displayCamera.allowHDR           = false;
            displayCamera.allowMSAA          = false;
        }

        /// <summary>
        /// Instantiates the overlay Canvas and the fullscreen <see cref="RawImage"/>
        /// that displays the upscaled pixel output.
        /// The Canvas uses <c>ScreenSpaceOverlay</c> at maximum sorting order so it
        /// always appears on top of any other UI in the scene.
        /// </summary>
        private void CreateCanvasOutput()
        {
            var canvasObject = new GameObject(CanvasName);
            outputCanvas = canvasObject.AddComponent<Canvas>();
            outputCanvas.renderMode  = RenderMode.ScreenSpaceOverlay;
            outputCanvas.sortingOrder = short.MaxValue;
            canvasObject.AddComponent<CanvasScaler>();
            // GraphicRaycaster is intentionally omitted: the output canvas is
            // display-only and must not participate in pointer-event raycasting.

            var outputObject = new GameObject("Pixel Render Output");
            outputObject.transform.SetParent(canvasObject.transform, false);
            outputImage = outputObject.AddComponent<RawImage>();

            var rect = outputImage.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            var shader = Shader.Find(ShaderName);
            if (shader != null)
            {
                outputMaterial = new Material(shader);
                outputImage.material = outputMaterial;
            }
            else
            {
                Debug.LogWarning(
                    $"[PixelCamera] Shader '{ShaderName}' not found. " +
                    "Ensure PixelOutline.shader is inside the package Runtime/Shaders folder.",
                    this
                );
            }
        }

        // ------------------------------------------------------------------ //
        // Render target
        // ------------------------------------------------------------------ //

        /// <summary>
        /// Destroys the current <see cref="RenderTexture"/> if one exists, then
        /// creates a fresh one sized to the calculated internal resolution.
        /// Also refreshes all dirty-tracking values so the next frame does not
        /// trigger an unnecessary rebuild.
        /// </summary>
        private void RebuildRenderTarget()
        {
            CalculateInternalResolution(out var width, out var height);

            currentWidth  = width;
            currentHeight = height;

            if (renderTexture != null)
            {
                targetCamera.targetTexture = null;
                renderTexture.Release();
                Destroy(renderTexture);
            }

            renderTexture = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32)
            {
                name             = "Dynamic Pixel RenderTexture",
                filterMode       = pointFiltering ? FilterMode.Point : FilterMode.Bilinear,
                wrapMode         = TextureWrapMode.Clamp,
                useMipMap        = false,
                autoGenerateMips = false
            };

            targetCamera.targetTexture = renderTexture;
            outputImage.texture        = renderTexture;

            if (outputMaterial != null)
            {
                outputMaterial.mainTexture = renderTexture;
            }

            // Snapshot current values to detect future changes.
            lastScreenWidth              = Screen.width;
            lastScreenHeight             = Screen.height;
            lastTargetVerticalResolution = targetVerticalResolution;
            lastScreenPixelScale         = screenPixelScale;
            lastMinVerticalResolution    = minVerticalResolution;
            lastMaxVerticalResolution    = maxVerticalResolution;
            lastScaleMode                = scaleMode;
            lastUseScreenAspect          = useScreenAspect;
            lastTargetAspect             = targetAspect;
            lastPointFiltering           = pointFiltering;
        }

        /// <summary>
        /// Calculates the pixel dimensions of the internal render target,
        /// ensuring they stay within [<see cref="minVerticalResolution"/>,
        /// <see cref="maxVerticalResolution"/>] and are always even numbers
        /// (to minimise sub-pixel shimmer on some GPU drivers).
        /// </summary>
        /// <param name="width">Calculated render width in pixels.</param>
        /// <param name="height">Calculated render height in pixels.</param>
        private void CalculateInternalResolution(out int width, out int height)
        {
            var aspect = useScreenAspect
                ? (float)Screen.width / Mathf.Max(1, Screen.height)
                : Mathf.Max(0.01f, targetAspect);

            if (scaleMode == PixelScaleMode.FixedVerticalResolution)
            {
                height = Mathf.Clamp(targetVerticalResolution, minVerticalResolution, maxVerticalResolution);
                width  = Mathf.RoundToInt(height * aspect);
            }
            else
            {
                var scale        = Mathf.Max(1, screenPixelScale);
                var scaledHeight = Mathf.Max(1, Screen.height / scale);
                height = Mathf.Clamp(scaledHeight, minVerticalResolution, maxVerticalResolution);
                width  = Mathf.RoundToInt(height * aspect);
            }

            width  = Mathf.Max(1, width);
            height = Mathf.Max(1, height);

            // Round up to even numbers to reduce half-pixel alignment issues.
            if ((width  & 1) == 1) width  += 1;
            if ((height & 1) == 1) height += 1;
        }

        // ------------------------------------------------------------------ //
        // Material / shader keyword management
        // ------------------------------------------------------------------ //

        /// <summary>
        /// Uploads outline settings to the GPU material only when
        /// <see cref="materialDirty"/> is set.
        /// <para>
        /// The outline mode is expressed as a shader keyword rather than a
        /// uniform integer. This produces three statically-compiled shader
        /// variants (<c>_OUTLINE_NONE</c>, <c>_OUTLINE_STRONG</c>,
        /// <c>_OUTLINE_SOFT</c>), eliminating dead texture samples in the
        /// no-outline path at the driver level.
        /// </para>
        /// </summary>
        private void ApplyMaterialIfDirty()
        {
            if (!materialDirty || outputMaterial == null)
            {
                return;
            }

            // Ensure exactly one keyword is active.
            outputMaterial.DisableKeyword(KwOutlineNone);
            outputMaterial.DisableKeyword(KwOutlineStrong);
            outputMaterial.DisableKeyword(KwOutlineSoft);

            switch (outlineMode)
            {
                case OutlineMode.StrongBlack:
                    outputMaterial.EnableKeyword(KwOutlineStrong);
                    break;
                case OutlineMode.SoftDark:
                    outputMaterial.EnableKeyword(KwOutlineSoft);
                    break;
                default:
                    outputMaterial.EnableKeyword(KwOutlineNone);
                    break;
            }

            outputMaterial.SetFloat("_Threshold",   outlineThreshold);
            outputMaterial.SetFloat("_SoftStrength", softOutlineStrength);
            outputMaterial.SetVector(
                "_TexelSizeCustom",
                new Vector4(
                    1f / Mathf.Max(1, currentWidth),
                    1f / Mathf.Max(1, currentHeight),
                    currentWidth,
                    currentHeight
                )
            );

            lastOutlineMode       = outlineMode;
            lastOutlineThreshold  = outlineThreshold;
            lastSoftOutlineStrength = softOutlineStrength;
            materialDirty = false;
        }

        // ------------------------------------------------------------------ //
        // Output rect / aspect ratio
        // ------------------------------------------------------------------ //

        /// <summary>
        /// Updates the <see cref="RawImage"/> anchors only when the aspect or
        /// stretch mode has changed (<see cref="rectDirty"/> flag).
        /// </summary>
        private void UpdateRectIfDirty()
        {
            if (!rectDirty)
            {
                return;
            }

            if (keepAspectRatio)
            {
                ApplyAspectRect();
            }
            else
            {
                StretchToScreen();
            }

            lastKeepAspectRatio = keepAspectRatio;
            rectDirty = false;
        }

        /// <summary>
        /// Adjusts the <see cref="RawImage"/> anchors to letterbox or pillarbox
        /// the output so that the pixel aspect ratio is preserved.
        /// </summary>
        private void ApplyAspectRect()
        {
            var activeAspect = useScreenAspect
                ? (float)currentWidth / Mathf.Max(1, currentHeight)
                : Mathf.Max(0.01f, targetAspect);

            var screenAspect = (float)Screen.width / Mathf.Max(1, Screen.height);
            var rect = outputImage.rectTransform;

            if (screenAspect > activeAspect)
            {
                // Screen is wider than the pixel frame: pillarbox (black bars on sides).
                var normalizedWidth = activeAspect / screenAspect;
                rect.anchorMin = new Vector2((1f - normalizedWidth) * 0.5f, 0f);
                rect.anchorMax = new Vector2((1f + normalizedWidth) * 0.5f, 1f);
            }
            else
            {
                // Screen is taller than the pixel frame: letterbox (black bars top/bottom).
                var normalizedHeight = screenAspect / activeAspect;
                rect.anchorMin = new Vector2(0f, (1f - normalizedHeight) * 0.5f);
                rect.anchorMax = new Vector2(1f, (1f + normalizedHeight) * 0.5f);
            }

            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        /// <summary>
        /// Stretches the <see cref="RawImage"/> to fill the entire screen,
        /// ignoring aspect ratio.
        /// </summary>
        private void StretchToScreen()
        {
            var rect = outputImage.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }
    }

    /// <summary>
    /// Backwards-compatibility alias for <see cref="PixelCamera"/>.
    /// </summary>
    /// <remarks>
    /// This class was renamed from <c>PixelRenderFeature</c> to <c>PixelCamera</c>
    /// to avoid naming confusion with URP's <c>ScriptableRendererFeature</c>.
    /// Replace all usages in your project with <see cref="PixelCamera"/>.
    /// </remarks>
    [Obsolete("PixelRenderFeature was renamed to PixelCamera to avoid confusion with URP ScriptableRendererFeature. " +
              "Replace all usages with PixelCamera.", error: false)]
    [RequireComponent(typeof(Camera))]
    public sealed class PixelRenderFeature : MonoBehaviour
    {
        private void Awake()
        {
            Debug.LogWarning(
                "[Pixelate] PixelRenderFeature is obsolete. " +
                "Replace this component with PixelCamera on the same GameObject.",
                this
            );
        }
    }
}

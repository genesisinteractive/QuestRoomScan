using System;
using System.Threading.Tasks;
using Meta.XR;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace Genesis.RoomScan
{
    /// <summary>
    /// Camera provider backed by Meta's PassthroughCameraAccess (Quest 3+).
    /// Provides intrinsics, extrinsics, and RGB frames from the headset cameras.
    ///
    /// <para>
    /// PCA discovery is <b>scene-wide</b> (not GameObject-local): if the Meta XR
    /// Building Block already dropped a <see cref="PassthroughCameraAccess"/>
    /// onto an OVRCameraRig, the provider re-uses it. Without scene-wide find
    /// we ended up with two PCA components fighting over the single native
    /// camera handle — first session worked, subsequent sessions stuck because
    /// PCA self-disables when <c>Play()</c> fails.
    /// </para>
    /// RGB capture starts only from <see cref="StartCapture"/> (scan start)
    /// and stops from <see cref="StopCapture"/>. The scene component is
    /// disabled at Awake so a Building Block left enabled does not open the
    /// headset cameras at boot. HEADSET_CAMERA is still requested by the host
    /// via <see cref="RequestCameraPermissionAsync"/> — that is independent
    /// of starting capture.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class PassthroughCameraProvider : MonoBehaviour, ICameraProvider, ICameraFrameTiming, ICameraFrameExposure
    {
        /// <summary>The Horizon OS permission required by PCA on Quest 3+.</summary>
        public const string CameraPermissionId = AndroidRuntimePermission.Camera;

        /// <summary>
        /// The default picture size, 1280×960: the sensor's full width cropped to 4:3 and scaled to 74 %. The
        /// refined atlas is coarser than these photos, so more pixels would not show on the headset.
        /// </summary>
        public static readonly Vector2Int StandardResolution = new(1280, 960);

        /// <summary>
        /// The whole sensor of a Quest 3 or 3S at its own scale, 1728×1728: 1.35 times the detail of
        /// <see cref="StandardResolution"/> each way and a third more height. For scans whose photos are used off the
        /// headset. Offered from Horizon OS v209; on an older system Meta's kit steps down to 1280×1280, the same view
        /// at the standard scale.
        /// </summary>
        public static readonly Vector2Int FullSensorResolution = new(1728, 1728);

        [SerializeField] private PassthroughCameraAccess.CameraPositionType cameraPosition =
            PassthroughCameraAccess.CameraPositionType.Left;
        [SerializeField, Tooltip("Picture size asked of the camera, for the live colour and every keyframe photo. " +
            "1280×960 is enough for everything that runs on the headset. 1728×1728 is the whole sensor, for photos " +
            "that will be used off it (offline reconstruction, photogrammetry, splat training): 2.4 times the pixels, " +
            "so about 12 MB instead of 5 MB in memory per capture, 2.4 times the JPEG time (on a worker) and twice " +
            "the keyframe folder. A size the headset does not offer is replaced by the next smaller one, the same " +
            "shape first.")]
        private Vector2Int requestedResolution = StandardResolution;
        [SerializeField] private int maxFramerate = 30;

        private PassthroughCameraAccess _pca;

        private void Awake()
        {
            AdoptOrFindPca();
            if (_pca != null)
                _pca.enabled = false;
        }

        /// <summary>
        /// Picture size asked of the camera, for the live colour and every keyframe photo. Default
        /// <see cref="StandardResolution"/>; see <see cref="FullSensorResolution"/>. Applied by the next
        /// <see cref="StartCapture"/>, so set it before a scan starts. A size the headset does not offer is replaced by
        /// the next smaller one, the same shape first; <see cref="CurrentResolution"/> is what the camera delivers.
        /// </summary>
        public Vector2Int RequestedResolution
        {
            get => requestedResolution;
            set => requestedResolution = Vector2Int.Max(value, Vector2Int.one);
        }

        /// <inheritdoc />
        public bool IsReady => _pca != null && _pca.IsPlaying && _pca.IsUpdatedThisFrame;

        /// <inheritdoc />
        public bool IsPlaying => _pca != null && _pca.IsPlaying;

        /// <inheritdoc />
        public Texture CurrentFrame => _pca != null && _pca.IsPlaying ? _pca.GetTexture() : null;

        /// <inheritdoc />
        public Pose CameraPose =>
            _pca != null && _pca.IsPlaying ? _pca.GetCameraPose() : Pose.identity;

        /// <inheritdoc />
        public double FrameTimeSeconds =>
            _pca != null && _pca.IsPlaying
                ? (_pca.Timestamp - DateTime.UnixEpoch).TotalSeconds
                : Time.realtimeSinceStartupAsDouble;

        /// <inheritdoc />
        public long FrameId => _pca != null && _pca.IsPlaying ? _pca.Timestamp.Ticks : 0L;

        /// <summary>
        /// The exposure of a recent passthrough frame. Meta's MR Utility Kit reports it from version 209.0.0 on; with
        /// an older one installed this is always false.
        /// </summary>
        public bool TryGetExposure(long frameId, out float exposureSeconds, out int iso)
        {
            exposureSeconds = 0f;
            iso = 0;
#if HAS_PCA_FRAME_METADATA
            if (frameId == 0L || _pca == null || !_pca.IsPlaying) return false;
            var metadata = _pca.GetFrameMetadata(new DateTime(frameId, DateTimeKind.Utc));
            if (metadata.HasValue)
            {
                exposureSeconds = (float)metadata.Value.ExposureDuration.TotalSeconds;
                iso = metadata.Value.SensorSensitivity;
            }
#endif
            return exposureSeconds > 0f || iso > 0;
        }

        /// <inheritdoc />
        public Vector2 FocalLength =>
            _pca != null && _pca.IsPlaying ? _pca.Intrinsics.FocalLength : Vector2.one;

        /// <inheritdoc />
        public Vector2 PrincipalPoint =>
            _pca != null && _pca.IsPlaying ? _pca.Intrinsics.PrincipalPoint : Vector2.zero;

        /// <inheritdoc />
        public Vector2 SensorResolution =>
            _pca != null && _pca.IsPlaying ? _pca.Intrinsics.SensorResolution : new Vector2(1280, 960);

        /// <inheritdoc />
        public Vector2 CurrentResolution =>
            _pca != null && _pca.IsPlaying
                ? new Vector2(_pca.CurrentResolution.x, _pca.CurrentResolution.y)
                : new Vector2(1280, 960);

        /// <summary>
        /// True when the user has granted the Horizon OS HEADSET_CAMERA
        /// permission. Always true outside Android device builds.
        /// </summary>
        public static bool HasCameraPermission
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            get => Permission.HasUserAuthorizedPermission(CameraPermissionId);
#else
            get => true;
#endif
        }

        /// <summary>
        /// Requests the HEADSET_CAMERA permission and resolves once the user
        /// accepts, denies, or dismisses the system dialog. Always resolves
        /// <c>true</c> outside Android device builds (no permission to request).
        /// Resolves <c>true</c> immediately if already granted.
        /// </summary>
        public static Task<bool> RequestCameraPermissionAsync()
            => AndroidRuntimePermission.RequestAsync(CameraPermissionId);

        /// <inheritdoc />
        public void StartCapture()
        {
            // No permission request here: RoomScanner.StartScanningAsync asks
            // through AndroidRuntimePermission (serialised) before bring-up. A
            // bare RequestUserPermission from this spot raced that queue.
            if (!AndroidRuntimePermission.Has(CameraPermissionId))
                Logger.Warning("HEADSET_CAMERA not granted — PCA will not deliver frames; scanning depth-only.");

            AdoptOrFindPca();
            if (_pca == null) return;

            // PCA forbids MaxFramerate changes while running. Drive it disabled
            // for the property writes, then re-enable so OnEnable runs cleanly.
            // No-op if it was already disabled.
            bool wasEnabled = _pca.enabled;
            if (wasEnabled) _pca.enabled = false;
            _pca.CameraPosition = cameraPosition;
            _pca.RequestedResolution = requestedResolution;
            _pca.MaxFramerate = maxFramerate;
            _pca.enabled = true;
            LogResolutions();
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        static Vector2Int s_loggedFor;
#endif

        /// <summary>The resolutions this headset's camera offers and the one in use, once per run and requested size:
        /// which image sizes a scan could ask for (the texture bake's detail and each keyframe's field of view follow
        /// from it).</summary>
        void LogResolutions()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (s_loggedFor == requestedResolution) return;
            s_loggedFor = requestedResolution;
            try
            {
                var list = PassthroughCameraAccess.GetSupportedResolutions(cameraPosition);
                Logger.Info($"PassthroughCameraProvider: requested {requestedResolution.x}x{requestedResolution.y} @ {maxFramerate} fps, " +
                            $"using {_pca.CurrentResolution.x}x{_pca.CurrentResolution.y}; " +
                            $"supported: {(list == null ? "none" : string.Join(", ", Array.ConvertAll(list, r => $"{r.x}x{r.y}")))}");
            }
            catch (Exception e)
            {
                Logger.Warning($"PassthroughCameraProvider: could not list supported resolutions: {e.Message}");
            }
#endif
        }

        /// <inheritdoc />
        public void StopCapture()
        {
            if (_pca != null)
                _pca.enabled = false;
        }

        private void AdoptOrFindPca()
        {
            // Scene-wide find: re-use the PCA from the Meta XR Building Block
            // (typically attached to OVRCameraRig). Falling back to a
            // GameObject-local AddComponent here was the bug that caused two
            // PCAs to race for the camera handle — PCA's native side allows
            // exactly one instance per camera position, so the second one
            // self-disables and from then on neither one plays.
            if (_pca != null) return;

            _pca = FindAnyObjectByType<PassthroughCameraAccess>(FindObjectsInactive.Include);
            if (_pca == null)
            {
                Logger.Warning("PassthroughCameraProvider: no PassthroughCameraAccess in scene — adding one to " +
                               $"'{gameObject.name}'. Prefer letting Meta's Building Block place it on the OVRCameraRig.");
                _pca = gameObject.AddComponent<PassthroughCameraAccess>();
                _pca.enabled = false;
            }
            else
            {
                Logger.Info($"PassthroughCameraProvider: adopted existing PassthroughCameraAccess on '{_pca.gameObject.name}'.");
            }
        }

        private void OnDestroy()
        {
            StopCapture();
        }
    }
}

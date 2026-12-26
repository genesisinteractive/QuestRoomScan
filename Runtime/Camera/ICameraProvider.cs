using UnityEngine;

namespace Genesis.RoomScan
{
    /// <summary>
    /// Interface for providing RGB camera frames and intrinsics to the scan pipeline.
    /// Implement this to plug in custom camera sources (Meta PassthroughCameraAccess,
    /// UXR QuestCamera, etc.).
    /// </summary>
    public interface ICameraProvider
    {
        /// <summary>True when the provider has a valid frame available this tick.</summary>
        bool IsReady { get; }

        /// <summary>True when the camera subsystem is actively running (may not have a new frame every tick).</summary>
        bool IsPlaying { get; }

        /// <summary>The most recent camera RGB frame as a GPU texture.</summary>
        Texture CurrentFrame { get; }

        /// <summary>World-space pose of the camera this frame.</summary>
        Pose CameraPose { get; }

        /// <summary>Camera intrinsic focal length in pixels (fx, fy).</summary>
        Vector2 FocalLength { get; }

        /// <summary>Camera intrinsic principal point in pixels (cx, cy).</summary>
        Vector2 PrincipalPoint { get; }

        /// <summary>Native sensor resolution in pixels.</summary>
        Vector2 SensorResolution { get; }

        /// <summary>Actual delivered frame resolution (may differ from sensor resolution).</summary>
        Vector2 CurrentResolution { get; }

        /// <summary>Begins camera frame acquisition.</summary>
        void StartCapture();

        /// <summary>Stops camera frame acquisition and releases resources.</summary>
        void StopCapture();
    }

    /// <summary>
    /// Optional companion to <see cref="ICameraProvider"/>: the capture time of
    /// <see cref="ICameraProvider.CurrentFrame"/>, in seconds on a monotonic
    /// clock. Lets consumers measure head motion between frames from the
    /// frames' own timestamps rather than from the app frame they were
    /// noticed in, which is quantised to the display rate.
    /// </summary>
    public interface ICameraFrameTiming
    {
        /// <summary>Capture time of the current frame, seconds. Any monotonic
        /// origin; only differences are used.</summary>
        double FrameTimeSeconds { get; }
    }

    /// <summary>
    /// Optional companion to <see cref="ICameraProvider"/>: how the camera exposed a frame. Auto-exposure follows what
    /// the camera sees, so the photos of one scan differ in brightness; with the exposure recorded beside each one
    /// (<c>"exp"</c> and <c>"iso"</c> in <c>frames.jsonl</c>) they can be brought to one scale afterwards.
    /// </summary>
    public interface ICameraFrameExposure
    {
        /// <summary>Names <see cref="ICameraProvider.CurrentFrame"/> for a later <see cref="TryGetExposure"/>.</summary>
        long FrameId { get; }

        /// <summary>
        /// The exposure of a recent frame. A camera can report it a frame or two after the picture, so ask when the
        /// pixels have been read back, not when the frame arrives.
        /// </summary>
        /// <param name="frameId">The frame's <see cref="FrameId"/>.</param>
        /// <param name="exposureSeconds">Exposure time in seconds, 0 when the camera did not report it.</param>
        /// <param name="iso">Sensor sensitivity (ISO, 100 is unity gain), 0 when the camera did not report it.</param>
        /// <returns>False when nothing is known about that frame.</returns>
        bool TryGetExposure(long frameId, out float exposureSeconds, out int iso);
    }
}

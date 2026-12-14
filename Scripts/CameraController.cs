using Godot;

/// <summary>
/// Third-person orbit camera, platformer style.
///
/// During play the mouse cursor is captured (hidden and locked), so moving the mouse always turns
/// the camera: horizontal movement orbits around the player (yaw), vertical movement tilts (pitch).
/// Esc frees the cursor; clicking the game captures it again. While the cursor is free, holding
/// right-click and dragging still turns the camera.
///
/// The camera stays wherever you leave it. Optionally (Auto Follow) it drifts back behind the
/// player while they run, after you've stopped moving the mouse for a moment.
///
/// Yaw is applied to this node (the pivot); pitch is applied to the SpringArm3D child.
/// Keeping them on separate nodes means the pivot only ever turns horizontally, so the
/// Player's camera-relative movement stays flat on the ground even when looking up or down.
/// </summary>
public partial class CameraController : Node3D
{
    #region Export Settings
    /// <summary>
    /// Mouse sensitivity, in degrees of rotation per pixel of mouse movement.
    /// </summary>
    [Export] private float _sensitivity = 0.2f;

    [ExportGroup("Pitch")]
    /// <summary>
    /// Lowest the camera can look (degrees). Negative = camera rises above the player and looks down.
    /// </summary>
    [Export] private float _minPitch = -70.0f;

    /// <summary>
    /// Highest the camera can look (degrees). Positive = camera drops toward the ground and looks up.
    /// </summary>
    [Export] private float _maxPitch = 30.0f;

    [ExportGroup("Zoom")]
    /// <summary>
    /// Closest the camera can get to the player, in meters of spring arm length.
    /// </summary>
    [Export] private float _minZoom = 1.5f;

    /// <summary>
    /// Furthest the camera can get from the player, in meters of spring arm length.
    /// </summary>
    [Export] private float _maxZoom = 8.0f;

    /// <summary>
    /// How many meters one scroll wheel notch moves the camera.
    /// </summary>
    [Export] private float _zoomStep = 0.5f;

    /// <summary>
    /// How quickly the camera glides to the new distance. Higher = snappier.
    /// </summary>
    [Export] private float _zoomSmoothing = 10.0f;

    [ExportGroup("Auto Follow")]
    /// <summary>
    /// Slowly swing the camera behind the player while they run. Off by default:
    /// some players love it, some find it fights them.
    /// </summary>
    [Export] private bool _autoFollow = false;

    /// <summary>
    /// How quickly the camera swings behind the player. Higher = faster.
    /// </summary>
    [Export] private float _autoFollowSpeed = 1.5f;

    /// <summary>
    /// Seconds after the last mouse movement before auto follow kicks in,
    /// so it never fights you while you're aiming the camera.
    /// </summary>
    [Export] private float _autoFollowDelay = 1.0f;

    [ExportGroup("References")]
    /// <summary>
    /// The spring arm that holds the camera. Pitch is applied here.
    /// </summary>
    [Export] private SpringArm3D _springArm;
    #endregion

    #region Private Fields
    /// <summary>
    /// Current Y-axis rotation (yaw) of the camera in degrees.
    /// </summary>
    private float _currentRotation = 0.0f;

    /// <summary>
    /// Current X-axis tilt of the spring arm in degrees, clamped between _minPitch and _maxPitch.
    /// </summary>
    private float _currentPitch = 0.0f;

    /// <summary>
    /// Spring arm length the camera is gliding toward. Scrolling changes this;
    /// the actual SpringLength catches up smoothly each frame.
    /// </summary>
    private float _targetZoom;

    /// <summary>
    /// Whether right-click is held: the way to turn the camera while the cursor is free.
    /// </summary>
    private bool _isRightMouseHeld = false;

    /// <summary>
    /// Seconds since the player last turned the camera, for the auto follow delay.
    /// </summary>
    private float _timeSinceCameraInput;

    /// <summary>
    /// The player this camera orbits, for auto follow.
    /// </summary>
    private CharacterBody3D _player;
    #endregion

    #region Godot Lifecycle
    public override void _Ready()
    {
        _player = GetParent() as CharacterBody3D;
        _currentRotation = RotationDegrees.Y;

        CaptureMouse(true);

        if (_springArm == null)
        {
            GD.PrintErr("CameraController: SpringArm is not set! Up/down and zoom camera control are disabled.");
            return;
        }

        _currentPitch = _springArm.RotationDegrees.X;

        // Don't let the spring arm collide with the player's own body, or it would
        // pull the camera in whenever the arm sweeps through the capsule
        if (_player != null)
        {
            _springArm.AddExcludedObject(_player.GetRid());
        }

        // Start from whatever length the spring arm was given in the scene, kept within limits
        _targetZoom = Mathf.Clamp(_springArm.SpringLength, _minZoom, _maxZoom);
    }

    /// <summary>
    /// Handles mouse capture, camera turning and zoom.
    /// </summary>
    /// <param name="event">The input event to process</param>
    public override void _UnhandledInput(InputEvent @event)
    {
        bool captured = Input.MouseMode == Input.MouseModeEnum.Captured;

        // Esc frees the cursor (to click other windows, or the editor)
        if (@event.IsActionPressed("ui_cancel") && captured)
        {
            CaptureMouse(false);
            GetViewport().SetInputAsHandled();
            return;
        }

        if (@event is InputEventMouseButton button)
        {
            // Clicking back into the game captures the cursor again. Eat the click so it
            // doesn't also count as gameplay input.
            if (button.ButtonIndex == MouseButton.Left && button.Pressed && !captured)
            {
                CaptureMouse(true);
                GetViewport().SetInputAsHandled();
                return;
            }

            if (button.ButtonIndex == MouseButton.Right)
                _isRightMouseHeld = button.Pressed;

            // Scroll wheel zooms in and out. Each notch arrives as a press event.
            if (button.Pressed && button.ButtonIndex == MouseButton.WheelUp)
                _targetZoom = Mathf.Clamp(_targetZoom - _zoomStep, _minZoom, _maxZoom);
            else if (button.Pressed && button.ButtonIndex == MouseButton.WheelDown)
                _targetZoom = Mathf.Clamp(_targetZoom + _zoomStep, _minZoom, _maxZoom);
        }

        // Turn the camera: always while captured, or while right-dragging with a free cursor
        if (@event is InputEventMouseMotion motion && (captured || _isRightMouseHeld))
        {
            // Horizontal mouse movement orbits around the player
            _currentRotation -= motion.Relative.X * _sensitivity;

            // Mouse Y grows downward on screen, so moving the mouse down makes pitch more
            // negative: the camera rises and looks down.
            _currentPitch = Mathf.Clamp(_currentPitch - motion.Relative.Y * _sensitivity, _minPitch, _maxPitch);

            _timeSinceCameraInput = 0;
            ApplyRotation();
        }
    }

    /// <summary>
    /// Called every frame: smooths zoom, and swings the camera behind the player if auto follow is on.
    /// </summary>
    /// <param name="delta">Time elapsed since last frame for smooth interpolation</param>
    public override void _Process(double delta)
    {
        float dt = (float)delta;
        _timeSinceCameraInput += dt;

        if (_autoFollow)
            UpdateAutoFollow(dt);

        // Glide toward the target zoom. Using 1 - e^(-k*dt) as the weight keeps the
        // smoothing feeling the same regardless of frame rate.
        if (_springArm != null && !Mathf.IsEqualApprox(_springArm.SpringLength, _targetZoom))
        {
            float weight = 1.0f - Mathf.Exp(-_zoomSmoothing * dt);
            _springArm.SpringLength = Mathf.Lerp(_springArm.SpringLength, _targetZoom, weight);
        }
    }
    #endregion

    #region Rotation
    /// <summary>
    /// Writes the current yaw to this pivot and the current pitch to the spring arm.
    /// </summary>
    private void ApplyRotation()
    {
        RotationDegrees = new Vector3(0, _currentRotation, 0);

        if (_springArm != null)
        {
            _springArm.RotationDegrees = new Vector3(_currentPitch, 0, 0);
        }
    }

    /// <summary>
    /// Eases the camera's yaw toward "behind the player's direction of travel".
    /// Skipped while the player is turning the camera, standing still, or running toward the
    /// camera (swinging round then would spin the view in the player's face).
    /// </summary>
    private void UpdateAutoFollow(float dt)
    {
        if (_player == null || _timeSinceCameraInput < _autoFollowDelay)
            return;

        Vector3 horizontal = new Vector3(_player.Velocity.X, 0, _player.Velocity.Z);
        if (horizontal.LengthSquared() < 1f)
            return;

        // Running back toward the camera: leave it alone
        Vector3 cameraForward = -GlobalBasis.Z;
        if (horizontal.Normalized().Dot(cameraForward) < -0.3f)
            return;

        // The yaw whose forward (-Z) points along the movement: forward is (-sin θ, 0, -cos θ)
        float targetYaw = Mathf.RadToDeg(Mathf.Atan2(-horizontal.X, -horizontal.Z));
        float weight = 1f - Mathf.Exp(-_autoFollowSpeed * dt);
        _currentRotation = Mathf.RadToDeg(Mathf.LerpAngle(
            Mathf.DegToRad(_currentRotation), Mathf.DegToRad(targetYaw), weight));
        ApplyRotation();
    }
    #endregion

    #region Mouse
    /// <summary>
    /// Captures (hides and locks) or frees the mouse cursor.
    /// </summary>
    private static void CaptureMouse(bool capture)
    {
        Input.MouseMode = capture ? Input.MouseModeEnum.Captured : Input.MouseModeEnum.Visible;
    }
    #endregion
}

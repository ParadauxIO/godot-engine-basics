using Godot;

/// <summary>
/// Third-person camera controller that orbits the player with mouse input.
/// Right-click and drag: horizontal movement turns the camera around the player (yaw),
/// vertical movement tilts it up and down (pitch). Both smoothly return to center on release.
///
/// Yaw is applied to this node (the pivot); pitch is applied to the SpringArm3D child.
/// Keeping them on separate nodes means the pivot only ever turns horizontally, so the
/// Player's camera-relative movement stays flat on the ground even when looking up or down.
/// </summary>
public partial class CameraController : Node3D
{
    #region Export Settings
    /// <summary>
    /// Mouse sensitivity for camera rotation. Higher values = faster rotation.
    /// </summary>
    [Export] private float _sensitivity = 0.2f;

    /// <summary>
    /// Speed at which camera returns to center position when mouse is released.
    /// Measured in degrees per second.
    /// </summary>
    [Export] private float _returnSpeed = 3.0f;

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

    [ExportGroup("References")]
    /// <summary>
    /// The spring arm that holds the camera. Pitch is applied here.
    /// </summary>
    [Export] private SpringArm3D _springArm;
    #endregion

    #region Private Fields
    /// <summary>
    /// Current Y-axis rotation of the camera in degrees.
    /// Positive values rotate clockwise, negative values rotate counter-clockwise.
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
    /// Tracks whether the right mouse button is currently pressed.
    /// Used to determine when camera rotation should be active.
    /// </summary>
    private bool _isMousePressed = false;
    #endregion

    #region Godot Lifecycle
    public override void _Ready()
    {
        if (_springArm == null)
        {
            GD.PrintErr("CameraController: SpringArm is not set! Up/down and zoom camera control are disabled.");
            return;
        }

        // Don't let the spring arm collide with the player's own body, or it would
        // pull the camera in whenever the arm sweeps through the capsule
        if (GetParent() is CollisionObject3D owner)
        {
            _springArm.AddExcludedObject(owner.GetRid());
        }

        // Start from whatever length the spring arm was given in the scene, kept within limits
        _targetZoom = Mathf.Clamp(_springArm.SpringLength, _minZoom, _maxZoom);
    }

    /// <summary>
    /// Handles unprocessed input events, specifically mouse button and motion events.
    /// Processes right-click to activate camera rotation and mouse movement for rotation.
    /// </summary>
    /// <param name="event">The input event to process</param>
    public override void _UnhandledInput(InputEvent @event)
    {
        // Track right mouse button press/release for camera rotation activation
        if (@event is InputEventMouseButton mouseButton && mouseButton.ButtonIndex == MouseButton.Right)
        {
            _isMousePressed = mouseButton.Pressed;
        }

        // Scroll wheel zooms in and out. Each notch arrives as a press event.
        if (@event is InputEventMouseButton wheel && wheel.Pressed)
        {
            if (wheel.ButtonIndex == MouseButton.WheelUp)
                _targetZoom = Mathf.Clamp(_targetZoom - _zoomStep, _minZoom, _maxZoom);
            else if (wheel.ButtonIndex == MouseButton.WheelDown)
                _targetZoom = Mathf.Clamp(_targetZoom + _zoomStep, _minZoom, _maxZoom);
        }

        // Handle mouse movement while right button is held down
        if (@event is InputEventMouseMotion mouseMotion && _isMousePressed)
        {
            // Horizontal mouse movement turns the camera around the player
            _currentRotation -= mouseMotion.Relative.X * _sensitivity; // Negative for natural camera movement

            // Vertical mouse movement tilts the camera. Mouse Y grows downward on screen,
            // so moving the mouse down makes pitch more negative: the camera rises and looks down.
            _currentPitch -= mouseMotion.Relative.Y * _sensitivity;
            _currentPitch = Mathf.Clamp(_currentPitch, _minPitch, _maxPitch);

            // Apply rotation immediately for responsive camera control
            ApplyRotation();
        }
    }

    /// <summary>
    /// Called every frame to handle camera return-to-center behavior.
    /// Smoothly rotates camera back to default position when not actively controlled.
    /// </summary>
    /// <param name="delta">Time elapsed since last frame for smooth interpolation</param>
    public override void _Process(double delta)
    {
        // Smoothly return camera to center when mouse is released
        if (!_isMousePressed && (_currentRotation != 0.0f || _currentPitch != 0.0f))
        {
            // Move both angles toward 0 at specified return speed
            float step = (float)(_returnSpeed * 90.0 * delta);
            _currentRotation = Mathf.MoveToward(_currentRotation, 0.0f, step);
            _currentPitch = Mathf.MoveToward(_currentPitch, 0.0f, step);
            ApplyRotation();
        }

        // Glide toward the target zoom. Using 1 - e^(-k*dt) as the weight keeps the
        // smoothing feeling the same regardless of frame rate.
        if (_springArm != null && !Mathf.IsEqualApprox(_springArm.SpringLength, _targetZoom))
        {
            float weight = 1.0f - Mathf.Exp(-_zoomSmoothing * (float)delta);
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
    #endregion
}

using System.Numerics;
using Godot;
using Vector2 = Godot.Vector2;
using Vector3 = Godot.Vector3;

/// <summary>
/// Player controller for a 3D character with camera-relative movement and smooth rotation.
/// Handles input processing, movement with gravity, and character model rotation.
/// Implements singleton pattern for easy access from other scripts.
/// </summary>
public partial class Player : CharacterBody3D
{
    #region Singleton
    /// <summary>
    /// Singleton instance for easy access to the player from other scripts
    /// </summary>
    public static Player Instance { get; private set; }
    #endregion

    #region Movement Settings
    [ExportGroup("Movement")]
    [Export] private float _baseMovementSpeed = 5f;
    /// <summary>
    /// How quickly the bean turns to face where it's moving. Higher = snappier.
    /// </summary>
    [Export] private float _rotationSpeed = 12f;

    [ExportGroup("Jumping")]
    [Export] private float _jumpVelocity = 4.5f;

    [ExportGroup("Stepping")]
    /// <summary>
    /// Tallest ledge the player walks up automatically, in meters. Anything higher is a wall.
    /// </summary>
    [Export] private float _maxStepHeight = 0.3f;

    [ExportGroup("Respawn")]
    /// <summary>
    /// If the player falls below this height (world Y, in meters), they're sent back to where they started.
    /// </summary>
    [Export] private float _fallLimit = -10f;

    #endregion

    #region References
    [ExportGroup("References")]
    [Export] private Node3D _playerModel;
    [Export] private CameraController _cameraController;

    #endregion

    #region Private Fields
    /// <summary>
    /// Current input direction from WASD keys, normalized between -1 and 1
    /// </summary>
    private Vector2 _inputDirection = Vector2.Zero;

    /// <summary>
    /// Distance from the player's origin down to its feet (bottom of the capsule). Set in _Ready.
    /// </summary>
    private float _feetOffset = 1.0f;

    /// <summary>
    /// True if HandleStepDown put the player onto a step last frame. Resting on a step's edge
    /// doesn't count as floor to Godot, so this stands in for IsOnFloor() while walking downstairs.
    /// </summary>
    private bool _steppedDownLastFrame;

    /// <summary>
    /// On the floor, or being walked down a staircase by HandleStepDown.
    /// </summary>
    private bool IsGrounded => IsOnFloor() || _steppedDownLastFrame;

    /// <summary>
    /// Where the player was placed in the level, recorded in _Ready. Respawns put them back here.
    /// </summary>
    private Transform3D _spawnTransform;

    /// <summary>
    /// Gravity value retrieved from project settings to match other physics objects
    /// </summary>
    private float gravity = ProjectSettings.GetSetting("physics/3d/default_gravity").AsSingle();
    #endregion

    #region Godot Lifecycle
    /// <summary>
    /// Called when the node enters the scene tree for the first time.
    /// Initializes the singleton instance and confirms script is working.
    /// </summary>
    public override void _Ready()
    {
        Instance = this;
        _spawnTransform = GlobalTransform;

        // Stick to the ground when walking *down* steps instead of briefly falling off each one.
        // The default snap (0.1 m) is shorter than a step, so match it to the step height.
        FloorSnapLength = _maxStepHeight;

        // Distance from the player's origin down to the bottom of its capsule, used to
        // know where the feet are when stepping
        if (GetNodeOrNull<CollisionShape3D>("CollisionShape3D") is { Shape: CapsuleShape3D capsule } shapeNode)
            _feetOffset = capsule.Height / 2 - shapeNode.Position.Y;
    }

    /// <summary>
    /// Called every physics frame (usually 60 FPS).
    /// Handles input, rotation, movement, and applies physics in the correct order.
    /// </summary>
    /// <param name="delta">Time elapsed since the last physics frame</param>
    public override void _PhysicsProcess(double delta)
    {
        HandleInput();
        HandleGravity(delta);
        HandleJump();
        HandleMovement();
        HandleRotation(delta);
        bool steppedUp = HandleStepUp(delta);

        bool wasGrounded = IsGrounded;
        MoveAndSlide();

        // Skip on the frame we stepped up: we're briefly airborne on purpose, and stepping
        // down would pull us straight back off the step we just climbed
        _steppedDownLastFrame = !steppedUp && HandleStepDown(wasGrounded);

        if (GlobalPosition.Y < _fallLimit)
            Respawn();
    }

    #endregion

    #region Respawn
    /// <summary>
    /// Puts the player back at their starting position, standing still.
    /// </summary>
    public void Respawn()
    {
        GlobalTransform = _spawnTransform;

        // Drop all the momentum from the fall, or they'd land at terminal velocity
        Velocity = Vector3.Zero;
        _steppedDownLastFrame = false;

        // Teleport cleanly instead of smoothing the jump across the map, if physics interpolation is on
        ResetPhysicsInterpolation();
    }
    #endregion

    #region Input Handling
    /// <summary>
    /// Processes input from WASD keys and converts to normalized direction vector.
    /// Uses Godot's Input.GetVector for automatic deadzone handling and normalization.
    /// </summary>
    private void HandleInput()
    {
        _inputDirection = Input.GetVector("move_right", "move_left", "move_backward", "move_forward");
    }
    #endregion


    #region Movement and Physics

    /// <summary>
    /// Pulls the player down while airborne. Vertical velocity builds up each frame,
    /// so falls accelerate naturally. Uses the project's default gravity setting.
    /// </summary>
    /// <param name="delta">Time elapsed since the last physics frame</param>
    private void HandleGravity(double delta)
    {
        if (IsOnFloor())
            return;

        Velocity = new Vector3(Velocity.X, Velocity.Y - gravity * (float)delta, Velocity.Z);
    }

    /// <summary>
    /// Lifts the player onto small ledges (stairs, curbs) they walk into.
    /// Works by "test moving" a copy of the player without actually moving it:
    ///   1. Would this frame's horizontal move hit a wall? If not, nothing to do.
    ///   2. Raise the test copy by _maxStepHeight (less if a ceiling is in the way).
    ///   3. From up there, is the same horizontal move clear? If not, it's a real wall.
    ///   4. Drop the copy back down onto whatever it's now standing over.
    ///   5. If that landing is walkable floor, lift the real player by the net height gained.
    /// MoveAndSlide then does the horizontal move as usual, now from on top of the step.
    /// </summary>
    /// <param name="delta">Time elapsed since the last physics frame</param>
    /// <returns>True if the player was lifted onto a step this frame</returns>
    private bool HandleStepUp(double delta)
    {
        // Only step while walking on the ground, not mid-jump or falling
        if (!IsGrounded || Velocity.Y > 0)
            return false;

        Vector3 horizontalMotion = new Vector3(Velocity.X, 0, Velocity.Z) * (float)delta;
        if (horizontalMotion.IsZeroApprox())
            return false;

        // 1. Blocked by something steeper than walkable floor?
        var forwardHit = new KinematicCollision3D();
        if (!TestMove(GlobalTransform, horizontalMotion, forwardHit))
            return false;
        if (forwardHit.GetNormal().AngleTo(UpDirection) <= FloorMaxAngle)
            return false; // a walkable slope: MoveAndSlide already handles those

        // 2. Raise up, stopping early under a low ceiling
        Transform3D test = GlobalTransform;
        Vector3 rise = UpDirection * _maxStepHeight;
        var ceilingHit = new KinematicCollision3D();
        if (TestMove(test, rise, ceilingHit))
            rise = ceilingHit.GetTravel();
        test.Origin += rise;

        // 3. Clear to move forward from up here?
        if (TestMove(test, horizontalMotion))
            return false; // still blocked: it's a wall, not a step
        test.Origin += horizontalMotion;

        // 4. Drop down onto the step
        var landingHit = new KinematicCollision3D();
        if (!TestMove(test, -rise, landingHit))
            return false; // nothing underneath to stand on

        // 5. Check the step's top is walkable floor. The capsule's rounded bottom lands on the
        // step's *edge*, and the contact normal there is tilted even when the step is flat,
        // so cast a short ray just past the edge to read the real surface instead.
        Vector3 edge = landingHit.GetPosition();
        Vector3 rayFrom = edge + horizontalMotion.Normalized() * 0.05f + UpDirection * 0.1f;
        var surface = CastDown(rayFrom, 0.2f);
        if (!IsWalkable(surface))
            return false;

        // 6. Lift the feet all the way onto the step's surface. Stopping where the capsule
        // first touched the edge would leave it perched on the corner, which isn't floor.
        // The ceiling check in step 2 already cleared everything up to `rise`.
        float feetHeight = (GlobalPosition - UpDirection * _feetOffset).Dot(UpDirection);
        float stepHeight = ((Vector3)surface["position"]).Dot(UpDirection) - feetHeight;
        if (stepHeight <= 0.01f || stepHeight > rise.Dot(UpDirection))
            return false;

        GlobalPosition += UpDirection * stepHeight;
        return true;
    }

    /// <summary>
    /// Keeps the player on the ground when walking *down* steps instead of launching off each one.
    /// Godot's built-in floor snap won't grab a step's edge (the rounded capsule touches it at a
    /// steep angle), so if we just walked off a ledge, look straight down from the feet: if there's
    /// walkable floor within _maxStepHeight, drop onto it.
    /// </summary>
    /// <param name="wasGrounded">Whether the player was grounded before this frame's MoveAndSlide</param>
    /// <returns>True if the player was dropped onto a step this frame</returns>
    private bool HandleStepDown(bool wasGrounded)
    {
        // Only when we just walked off something, not when jumping or already falling
        if (!wasGrounded || IsOnFloor() || Velocity.Y > 0)
            return false;

        // Is there walkable floor not far below? The capsule's rounded bottom is often still
        // resting on the edge of the step behind, which holds the feet a little above the step
        // they're over, so look further than one step for the floor itself.
        Vector3 feet = GlobalPosition - UpDirection * _feetOffset;
        var surface = CastDown(feet + UpDirection * 0.01f, _maxStepHeight * 2);
        if (!IsWalkable(surface))
            return false;

        // Can the body actually drop onto something within one step's height?
        // If not, it's a real ledge: let gravity take over.
        var hit = new KinematicCollision3D();
        if (!TestMove(GlobalTransform, -UpDirection * _maxStepHeight, hit))
            return false;
        GlobalPosition += hit.GetTravel();

        // Landed: don't carry the first frame of fall speed into the next step
        Velocity = new Vector3(Velocity.X, 0, Velocity.Z);
        return true;
    }

    /// <summary>
    /// Casts a ray straight down from a point, ignoring the player's own body.
    /// Returns Godot's ray result (empty if nothing was hit).
    /// </summary>
    private Godot.Collections.Dictionary CastDown(Vector3 from, float length)
    {
        var query = PhysicsRayQueryParameters3D.Create(
            from, from - UpDirection * length, CollisionMask, new Godot.Collections.Array<Rid> { GetRid() });
        return GetWorld3D().DirectSpaceState.IntersectRay(query);
    }

    /// <summary>
    /// True if a ray hit landed on a surface flat enough to stand on.
    /// </summary>
    private bool IsWalkable(Godot.Collections.Dictionary rayHit) =>
        rayHit.Count > 0 && ((Vector3)rayHit["normal"]).AngleTo(UpDirection) <= FloorMaxAngle;

    /// <summary>
    /// Launches the player upward when the jump action is pressed while standing on the floor.
    /// IsActionJustPressed means holding the key doesn't repeat-jump.
    /// </summary>
    private void HandleJump()
    {
        if (Input.IsActionJustPressed("move_jump") && IsGrounded)
        {
            Velocity = new Vector3(Velocity.X, _jumpVelocity, Velocity.Z);
        }
    }

    /// <summary>
    /// Handles player movement based on input direction and camera orientation
    /// Uses camera-relative movement so forward always moves where the camera is looking
    /// </summary>
    private void HandleMovement()
    {
        // If no input is detected, stop horizontal movement but keep vertical velocity (for gravity/jumping)
        if (_inputDirection == Vector2.Zero)
        {
            Vector3 newVelocity = new Vector3(0, Velocity.Y, 0);
            Velocity = newVelocity;

            //TODO: Add animation logic
            return;
        }

        if (_cameraController == null || _playerModel == null)
        {
            GD.PrintErr("CameraController and/or PlayerModel is not set!");
            return;
        }

        // Get camera directions for movement calculation
        // Negative Z because Godot's camera looks down negative Z axis by default
        Vector3 cameraForward = -_cameraController.GlobalBasis.Z;

        // Negative X to match typical right-hand coordinate system expectations
        Vector3 cameraRight = -_cameraController.GlobalBasis.X;

        // Combine forward/back and left/right input into one direction along the ground.
        // Input.GetVector already keeps this at length 1 or less, so diagonals aren't faster
        // and a gamepad stick pushed halfway moves at half speed.
        Vector3 moveDirection = cameraForward * _inputDirection.Y + cameraRight * _inputDirection.X;

        // Same speed in every direction: the bean turns to face where it's going (HandleRotation),
        // so there's no walking backwards to slow down for
        Velocity = new Vector3(moveDirection.X * _baseMovementSpeed, Velocity.Y, moveDirection.Z * _baseMovementSpeed);

        //Animation stuff
        //Vector2 locomotionDirection = new Vector2(_inputDirection.X, -_inputDirection.Y);
        //TODO: call set locomotion
    }
    #endregion

    #region Rotation
    /// <summary>
    /// Smoothly turns the player model to face the direction it's moving, like most 3D platformers.
    /// When standing still it keeps facing wherever it last moved.
    /// </summary>
    /// <param name="delta">Time elapsed since the last physics frame</param>
    private void HandleRotation(double delta)
    {
        if (_playerModel == null)
        {
            GD.PrintErr("PlayerModel is not set!");
            return;
        }

        Vector3 horizontal = new Vector3(Velocity.X, 0, Velocity.Z);
        if (horizontal.LengthSquared() < 0.01f)
            return;

        // The model's face points along its -Z. A yaw of θ turns -Z to (-sin θ, 0, -cos θ),
        // so the yaw that faces the movement direction is atan2(-x, -z).
        float targetAngle = Mathf.Atan2(-horizontal.X, -horizontal.Z);

        // LerpAngle takes the short way round (never spins 350° instead of 10°).
        // The 1 - e^(-speed * dt) weight makes the turn feel the same at any frame rate.
        float weight = 1f - Mathf.Exp(-_rotationSpeed * (float)delta);
        float smoothAngle = Mathf.LerpAngle(_playerModel.Rotation.Y, targetAngle, weight);

        // Keep the angle in -180°..180° so it doesn't creep upward after many turns
        smoothAngle = Mathf.Wrap(smoothAngle, -Mathf.Pi, Mathf.Pi);

        _playerModel.Rotation = new Vector3(_playerModel.Rotation.X, smoothAngle, _playerModel.Rotation.Z);
    }
    #endregion
}
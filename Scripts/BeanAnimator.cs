using Godot;

/// <summary>
/// Procedural animation that gives the bean some life, driven entirely by the player's velocity:
///   - Squash on landing and stretch on jumping, on a springy bounce
///   - A hop and side-to-side waddle while walking
///   - Leaning into the direction of movement
///   - A sprout on top that wobbles behind the body's motion
///   - Blinking, and gentle breathing when standing still
///
/// Attach to a "Rig" node whose origin is at the bean's feet: scaling and tilting then happen
/// from the ground up, like a real squishy thing. The Player script turns the rig's parent to
/// face the camera; this script only touches the rig, so the two never fight.
/// </summary>
public partial class BeanAnimator : Node3D
{
    #region Settings
    [ExportGroup("References")]
    [Export] private CharacterBody3D _body;
    /// <summary>Parent of both eyes, placed at eye height. Squashed flat to blink.</summary>
    [Export] private Node3D _eyes;
    /// <summary>The sprout on top, pivoting at its base.</summary>
    [Export] private Node3D _sprout;

    [ExportGroup("Squash & Stretch")]
    /// <summary>How strongly the squash springs back to normal. Higher = quicker bounce.</summary>
    [Export] private float _squashStiffness = 180f;
    /// <summary>How quickly the bounce settles. Lower = more wobbly.</summary>
    [Export] private float _squashDamping = 12f;
    /// <summary>Squash kick per m/s of fall speed when landing.</summary>
    [Export] private float _landingKick = 1.0f;
    /// <summary>Stretch kick when jumping.</summary>
    [Export] private float _jumpKick = 2.5f;

    [ExportGroup("Walking")]
    /// <summary>How high each step hops, in meters.</summary>
    [Export] private float _bobHeight = 0.06f;
    /// <summary>Hops per meter walked.</summary>
    [Export] private float _stepsPerMeter = 0.8f;
    /// <summary>Side-to-side roll per step, in degrees.</summary>
    [Export] private float _waddleDegrees = 6f;
    /// <summary>Lean into movement, in degrees per m/s of speed.</summary>
    [Export] private float _leanDegreesPerSpeed = 2f;

    [ExportGroup("Idle")]
    /// <summary>How much the bean grows and shrinks while breathing (0.015 = 1.5%).</summary>
    [Export] private float _breathAmount = 0.015f;
    /// <summary>Breaths per second.</summary>
    [Export] private float _breathRate = 0.5f;
    #endregion

    #region State
    // Squash spring: positive = stretched tall, negative = squashed flat
    private float _squash, _squashVelocity;

    // Walk cycle
    private float _walkPhase, _walkBlend;
    private float _breathTime;

    // Current lean in radians (X = forward/back, Z = side to side)
    private Vector2 _lean;

    // Sprout wobble springs, one per tilt axis
    private Vector2 _sproutAngle, _sproutVelocity;

    // Blinking
    private float _timeToBlink, _blinkTimeLeft;

    // Landing / jump detection
    private bool _wasGrounded = true;
    private float _airVerticalSpeed;
    private float _lastVerticalSpeed;

    private Vector3 _restPosition;

    private const float BlinkDuration = 0.12f;
    #endregion

    public override void _Ready()
    {
        _restPosition = Position;
        ScheduleNextBlink();
    }

    public override void _Process(double delta)
    {
        if (_body == null)
            return;

        float dt = (float)delta;
        Vector3 velocity = _body.Velocity;

        // Walking down stairs, the player isn't "on floor" to Godot, but its vertical speed is held at 0
        bool grounded = _body.IsOnFloor() || Mathf.Abs(velocity.Y) < 0.01f;

        UpdateSquash(dt, velocity, grounded);
        UpdateWalk(dt, velocity, grounded);
        UpdateLean(dt, velocity);
        UpdateSprout(dt);
        UpdateBlink(dt);
        ApplyPose();
    }

    #region Squash & Stretch
    /// <summary>
    /// A damped spring: kicks from jumping and landing set it bouncing, and it settles back to
    /// normal on its own. While airborne it also leans toward stretching when moving fast vertically.
    /// </summary>
    private void UpdateSquash(float dt, Vector3 velocity, bool grounded)
    {
        if (!grounded)
            _airVerticalSpeed = velocity.Y;

        // Landed: squash in proportion to how fast we were falling
        if (grounded && !_wasGrounded)
            _squashVelocity -= Mathf.Max(0, -_airVerticalSpeed) * _landingKick;

        // Jumped: vertical speed went from resting to strongly upward
        if (velocity.Y > 3f && _lastVerticalSpeed <= 0.5f)
            _squashVelocity += _jumpKick;

        _wasGrounded = grounded;
        _lastVerticalSpeed = velocity.Y;

        // Mid-air, stretch slightly along the direction of travel
        float target = grounded ? 0f : Mathf.Clamp(Mathf.Abs(velocity.Y) * 0.01f, 0f, 0.06f);

        // Spring physics: pull toward the target, slowed by damping
        float acceleration = _squashStiffness * (target - _squash) - _squashDamping * _squashVelocity;
        _squashVelocity += acceleration * dt;
        _squash = Mathf.Clamp(_squash + _squashVelocity * dt, -0.5f, 0.5f);
    }
    #endregion

    #region Walking
    /// <summary>
    /// Advances the walk cycle by distance travelled, so hops match the speed of movement,
    /// and blends the walk in and out smoothly as the player starts and stops.
    /// </summary>
    private void UpdateWalk(float dt, Vector3 velocity, bool grounded)
    {
        float horizontalSpeed = new Vector2(velocity.X, velocity.Z).Length();
        bool walking = grounded && horizontalSpeed > 0.1f;

        _walkBlend = Mathf.Lerp(_walkBlend, walking ? 1f : 0f, 1f - Mathf.Exp(-10f * dt));

        // One hop every half turn of the sine wave
        _walkPhase += horizontalSpeed * _stepsPerMeter * Mathf.Pi * dt;
        _breathTime += dt;
    }
    #endregion

    #region Lean
    /// <summary>
    /// Tilts the bean toward where it's moving. Velocity is converted into the body's own space
    /// first, so "forward" means the way the bean is facing, not world -Z.
    /// </summary>
    private void UpdateLean(float dt, Vector3 velocity)
    {
        // Parent's basis, not ours: our own lean would otherwise feed back into the calculation
        Basis facing = GetParent<Node3D>().GlobalBasis;
        Vector3 localVelocity = facing.Inverse() * new Vector3(velocity.X, 0, velocity.Z);

        float perSpeed = Mathf.DegToRad(_leanDegreesPerSpeed);

        // Moving forward (-Z) tips the top forward: a negative rotation about X.
        // Moving right (+X) tips the top right: a negative rotation about Z.
        var target = new Vector2(localVelocity.Z * perSpeed, -localVelocity.X * perSpeed);
        _lean = _lean.Lerp(target, 1f - Mathf.Exp(-8f * dt));
    }
    #endregion

    #region Sprout
    /// <summary>
    /// Secondary motion: the sprout springs toward the opposite of the lean, so it trails
    /// behind the body like it has a bit of weight, then wobbles back upright.
    /// </summary>
    private void UpdateSprout(float dt)
    {
        if (_sprout == null)
            return;

        // Lag behind: lean back when the body leans forward. Squashing flicks it too.
        Vector2 target = -_lean * 1.5f + new Vector2(_squashVelocity * 0.05f, 0);

        const float stiffness = 90f, damping = 6f;
        Vector2 acceleration = stiffness * (target - _sproutAngle) - damping * _sproutVelocity;
        _sproutVelocity += acceleration * dt;
        _sproutAngle += _sproutVelocity * dt;
    }
    #endregion

    #region Blinking
    private void ScheduleNextBlink() => _timeToBlink = (float)GD.RandRange(2.0, 5.0);

    private void UpdateBlink(float dt)
    {
        if (_blinkTimeLeft > 0)
        {
            _blinkTimeLeft -= dt;
            return;
        }

        _timeToBlink -= dt;
        if (_timeToBlink <= 0)
        {
            _blinkTimeLeft = BlinkDuration;
            ScheduleNextBlink();
        }
    }
    #endregion

    #region Apply
    /// <summary>
    /// Combines everything into the rig's position, rotation and scale, plus the eyes and sprout.
    /// </summary>
    private void ApplyPose()
    {
        // Hop: |sin| gives one bump per step
        float hop = Mathf.Abs(Mathf.Sin(_walkPhase)) * _bobHeight * _walkBlend;
        Position = _restPosition + new Vector3(0, hop, 0);

        // Waddle: sin changes sign each step, rolling left then right
        float waddle = Mathf.Sin(_walkPhase) * Mathf.DegToRad(_waddleDegrees) * _walkBlend;
        Rotation = new Vector3(_lean.X, 0, _lean.Y + waddle);

        // Breathing fades out while walking
        float breath = Mathf.Sin(_breathTime * Mathf.Tau * _breathRate) * _breathAmount * (1f - _walkBlend);

        // Stretch tall, and get thinner to keep roughly the same volume (1 / sqrt keeps x*y*z ≈ 1)
        float tall = 1f + _squash + breath;
        float wide = 1f / Mathf.Sqrt(tall);
        Scale = new Vector3(wide, tall, wide);

        if (_eyes != null)
            _eyes.Scale = new Vector3(1, _blinkTimeLeft > 0 ? 0.1f : 1f, 1);

        if (_sprout != null)
            _sprout.Rotation = new Vector3(_sproutAngle.X, 0, _sproutAngle.Y);
    }
    #endregion
}

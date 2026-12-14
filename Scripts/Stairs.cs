using Godot;

/// <summary>
/// Builds a straight staircase out of boxes from a few settings, live in the editor.
/// Change Step Count, Step Height, Step Depth or Width in the Inspector and the stairs rebuild.
///
/// Layout: the first step starts at this node's origin and the stairs climb toward -Z
/// (Godot's "forward"). Each step is a solid block down to y = 0, so there are no gaps
/// under or between steps. Place the node with its origin on the floor at the bottom of the stairs.
///
/// The steps are generated each time the scene loads and aren't saved into the scene file,
/// so edit them through these settings rather than by hand.
/// </summary>
[Tool]
public partial class Stairs : Node3D
{
    #region Settings
    private int _stepCount = 10;
    private float _stepHeight = 0.25f;
    private float _stepDepth = 0.4f;
    private float _width = 2.0f;
    private Material _stepMaterial;
    private Material _alternateStepMaterial;

    [ExportGroup("Shape")]
    /// <summary>
    /// Number of steps.
    /// </summary>
    [Export(PropertyHint.Range, "1,200,1")]
    public int StepCount { get => _stepCount; set { _stepCount = Mathf.Max(1, value); Rebuild(); } }

    /// <summary>
    /// Rise of each step, in meters. Keep this at or below the Player's Max Step Height (0.3)
    /// so the player can walk up them.
    /// </summary>
    [Export(PropertyHint.Range, "0.05,1,0.01,suffix:m")]
    public float StepHeight { get => _stepHeight; set { _stepHeight = Mathf.Max(0.01f, value); Rebuild(); } }

    /// <summary>
    /// Depth of each step's tread (how far you walk forward per step), in meters.
    /// </summary>
    [Export(PropertyHint.Range, "0.1,2,0.01,suffix:m")]
    public float StepDepth { get => _stepDepth; set { _stepDepth = Mathf.Max(0.05f, value); Rebuild(); } }

    /// <summary>
    /// Side-to-side width of the stairs, in meters.
    /// </summary>
    [Export(PropertyHint.Range, "0.25,20,0.05,suffix:m")]
    public float Width { get => _width; set { _width = Mathf.Max(0.1f, value); Rebuild(); } }

    [ExportGroup("Look")]
    /// <summary>
    /// Material for every step (or every other step, if Alternate Step Material is set).
    /// </summary>
    [Export]
    public Material StepMaterial { get => _stepMaterial; set { _stepMaterial = value; Rebuild(); } }

    /// <summary>
    /// Optional second material for every other step, which makes the edges easier to read.
    /// </summary>
    [Export]
    public Material AlternateStepMaterial { get => _alternateStepMaterial; set { _alternateStepMaterial = value; Rebuild(); } }
    #endregion

    /// <summary>
    /// Total height climbed, from the bottom of the first step to the top of the last.
    /// </summary>
    public float TotalHeight => _stepCount * _stepHeight;

    /// <summary>
    /// Total distance covered along -Z from the first riser to the back of the last step.
    /// </summary>
    public float TotalLength => _stepCount * _stepDepth;

    private StaticBody3D _generated;

    public override void _Ready() => Rebuild();

    /// <summary>
    /// Throws away the current steps and builds new ones from the settings.
    /// One StaticBody3D holds a box collider and a box mesh for every step.
    /// </summary>
    private void Rebuild()
    {
        // Settings are applied while the scene is still loading; _Ready builds once it's in the tree
        if (!IsInsideTree())
            return;

        if (_generated != null)
        {
            RemoveChild(_generated);
            _generated.QueueFree();
        }

        _generated = new StaticBody3D { Name = "GeneratedSteps" };

        for (int i = 0; i < _stepCount; i++)
        {
            // Step i is a solid block from the floor up to its tread
            float height = (i + 1) * _stepHeight;
            var size = new Vector3(_width, height, _stepDepth);
            var center = new Vector3(0, height / 2, -(i + 0.5f) * _stepDepth);

            _generated.AddChild(new CollisionShape3D
            {
                Name = $"Collision{i + 1}",
                Shape = new BoxShape3D { Size = size },
                Position = center,
            });

            bool alternate = i % 2 == 1 && _alternateStepMaterial != null;
            _generated.AddChild(new MeshInstance3D
            {
                Name = $"Step{i + 1}",
                Mesh = new BoxMesh { Size = size },
                Position = center,
                MaterialOverride = alternate ? _alternateStepMaterial : _stepMaterial,
            });
        }

        // Internal: not listed in the Scene dock and not saved into the .tscn
        AddChild(_generated, false, InternalMode.Back);
    }
}

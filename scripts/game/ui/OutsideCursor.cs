using Godot;

/// <summary>
/// With Tablet Input the real pointer can leave the play area while the game cursor waits at the edge. This shows a
/// colored copy of the cursor at the pointer while it's outside, so you can see where to come back in. It's drawn in
/// the playfield just behind the game cursor, so the game cursor stays on top where they overlap
/// </summary>
public partial class OutsideCursor : Node
{
    private const float depth = -0.005f;

    private MeshInstance3D mesh;
    private StandardMaterial3D material;

    /// <summary>
    /// Made on demand: the game scene is cached and re-entered for every map, so this can't rely on _Ready
    /// </summary>
    private void create()
    {
        var runner = Game.Instance.Runner;

        // Same look as the game cursor, but never hidden by anything in the space: no depth test, and a lower
        // render priority than the game cursor so that still draws on top where they overlap
        material = (runner.Cursor.GetActiveMaterial(0)?.Duplicate() as StandardMaterial3D) ?? new StandardMaterial3D();
        material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
        material.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded;
        material.NoDepthTest = true;
        material.DisableFog = true;
        material.DisableAmbientLight = true;
        material.DistanceFadeMode = BaseMaterial3D.DistanceFadeModeEnum.Disabled;
        material.RenderPriority = (runner.Cursor.GetActiveMaterial(0)?.RenderPriority ?? 0) - 1;

        mesh = new MeshInstance3D
        {
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Name = "OutsideCursor",
            Mesh = runner.Cursor.Mesh,
            MaterialOverride = material,
            Visible = false,
        };
        runner.Grid.AddChild(mesh);
    }

    public override void _Process(double delta)
    {
        var game = Game.Instance;
        var attempt = Game.Attempt;
        var settings = attempt?.Settings;

        bool show =
            SceneManager.Scene is Game
            && game != null
            && settings != null
            && settings.TabletInput
            && settings.OutsideCursor
            && !attempt.IsReplay
            && game.Runner.Playing
            && !game.Menu.Shown
            && game.CursorManager.PointerOutside;

        if (!show)
        {
            if (IsInstanceValid(mesh))
                mesh.Visible = false;

            return;
        }

        if (!IsInstanceValid(mesh) || !mesh.IsInsideTree())
            create();

        // Where the pointer's ray meets the playfield, just behind the game cursor
        var camera = game.Runner.Camera;
        var grid = game.Runner.Grid;
        var pointer = game.CursorManager.PointerPosition;
        var plane = new Plane(grid.GlobalBasis.Z.Normalized(), grid.ToGlobal(new Vector3(0, 0, depth)));

        if (plane.IntersectsRay(camera.ProjectRayOrigin(pointer), camera.ProjectRayNormal(pointer)) is not Vector3 hit)
        {
            mesh.Visible = false;
            return;
        }

        material.AlbedoTexture = SkinManager.Instance.Skin.OutsideCursorImage;
        mesh.Transform = game.Runner.Cursor.Transform with { Origin = grid.ToLocal(hit) };
        mesh.Visible = true;
    }
}

using System;
using System.Collections.Generic;
using Godot;

public partial class SceneManager : Node
{
    private static SubViewportContainer backgroundContainer;

    private static SubViewport backgroundViewport;

    private static string activeScenePath;

    public static SceneManager Instance { get; private set; }

    public static Window Root;

    public static Dictionary<string, BaseScene> Scenes = [];

    public static BaseScene Scene;

    public static BaseSpace Space;

    public static Panel VolumePanel;
    public static Panel OffsetPanel;

    public override void _EnterTree()
    {
        Instance = this;
        Root = GetTree().Root;
        VolumePanel = GetNode<Panel>("Volume");
        OffsetPanel = GetNode<Panel>("Offset");
    }

    public override void _Ready()
    {
        backgroundContainer = GetNode<SubViewportContainer>("Background");
        backgroundViewport = backgroundContainer.GetNode<SubViewport>("SubViewport");

        if (!Rhythia.TempMode)
        {
            Load("res://scenes/loading.tscn");
        }
    }

    /// <summary>
    /// Free the cached scenes that aren't on screen. They sit outside the tree, so the engine would tear down their
    /// rendering resources on its own at exit and then C# would free them a second time, crashing on the way out
    /// ("double free or corruption")
    /// </summary>
    public static void FreeCachedScenes()
    {
        foreach (var scene in Scenes.Values)
        {
            try
            {
                if (IsInstanceValid(scene) && !scene.IsInsideTree())
                    scene.Free();
            }
            catch (Exception exception)
            {
                Logger.Error($"Couldn't free a cached scene on quit: {exception.Message}");
            }
        }

        Scenes.Clear();
    }

    public static void ReloadCurrentScene()
    {
        Load(activeScenePath, true);
    }

    public static void Load(string path, bool skipTransition = false)
    {
        bool isSceneLoaded = Scenes.TryGetValue(path, out BaseScene loadedScene);
        var newScene = isSceneLoaded ? loadedScene : (BaseScene)ResourceLoader.Load<PackedScene>(path).Instantiate();

        //         temp solution until these scenes are non-static
        if (!isSceneLoaded && newScene.Name != "SceneResults")
        {
            Scenes[path] = newScene;
        }

        var outTween = Instance.CreateTween().SetTrans(Tween.TransitionType.Quad);

        if (Scene != null)
        {
            outTween.TweenProperty(Scene.Transition, "self_modulate", Color.FromHtml("ffffffff"), skipTransition ? 0 : 0.25);
        }

        outTween.TweenCallback(
            Callable.From(() =>
            {
                removeScene(Scene);

                activeScenePath = path;
                Scene = newScene;

                try
                {
                    addScene(newScene);
                }
                catch (Exception exception)
                {
                    // A scene that throws while loading would otherwise leave its black transition
                    // rect stuck on screen with nothing to fade it out
                    Logger.Error(exception);
                }

                newScene.Transition.SelfModulate = Color.FromHtml("ffffffff");
                Instance
                    .CreateTween()
                    .SetTrans(Tween.TransitionType.Quad)
                    .TweenProperty(newScene.Transition, "self_modulate", Color.FromHtml("ffffff00"), skipTransition ? 0 : 0.25);
            })
        );
    }

    private static void addScene(BaseScene scene, bool updateSpace = true)
    {
        if (scene == null || scene.GetParent() == Instance)
        {
            return;
        }

        if (updateSpace)
        {
            addSpace(scene.GetSpace(), scene.AddSpaceAsChild);
        }

        Instance.AddChild(scene);
        scene.Load();
    }

    private static void removeScene(BaseScene scene, bool updateSpace = true)
    {
        if (scene == null || scene.GetParent() != Instance)
        {
            return;
        }

        scene.Unload();
        Instance.RemoveChild(scene);

        // also temp
        if (scene.Name == "SceneResults")
        {
            scene.QueueFree();
        }

        if (updateSpace)
        {
            removeSpace();
        }
    }

    private static void addSpace(BaseSpace space, bool addToScene = false)
    {
        if (space == null || space.GetParent() == backgroundViewport)
        {
            return;
        }

        if (addToScene)
        {
            Scene.AddChild(space);
            Scene.MoveChild(space, 0);
        }
        else
        {
            backgroundViewport.AddChild(space);
        }

        space.Load();

        backgroundContainer.Visible = !addToScene;
        Space = space;
    }

    private static void removeSpace()
    {
        if (Space == null)
        {
            return;
        }

        Space.GetParent().RemoveChild(Space);

        Space = null;
    }
}

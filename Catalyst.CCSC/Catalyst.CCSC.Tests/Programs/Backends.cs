interface IRenderer {

    int Draw(int x, int y);

}

interface IWindow {

    int Width { get; }

}

interface IBackend : IRenderer, IWindow { }

sealed class Raster : IBackend {

    public int Width => 1920;

    public int Draw(int x, int y) => x + y;

}

sealed class Tiles : IBackend {

    public int Width => 2560;

    public int Draw(int x, int y) => x * y;

}

sealed class Unused : IBackend {

    [CCSC.NativeImport("unreachable_renderer")]
    private static extern int Submit(int x);

    public int Width => 0;

    public int Draw(int x, int y) => Submit(x);

}

sealed class Application {

    private IBackend backend;

    public Application(IBackend backend) {
        this.backend = backend;
    }

    public int Render(int x, int y) {
        IBackend selected = backend;
        return selected != null ? selected.Draw(x, y) : 0;
    }

}

public static class Backends {

    private static IBackend Select(bool tiles) => tiles ? new Tiles() : new Raster();

    public static int Static(int x, int y) => new Application(new Raster()).Render(x, y);

    public static int Runtime(int x, int y) {
        IBackend selected = Select(x > y);
        Application app = new Application(selected);
        return app.Render(x, y) + selected.Width;
    }

}

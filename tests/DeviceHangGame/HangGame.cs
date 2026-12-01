using System;
using System.IO;
using OneGame.Core;
using System.Diagnostics;
using DeviceHangGame.Shaders;
using OneGame.Host;
using OneGame.UI;
using RecursiveAI.OneGpu;

namespace DeviceHangGame;

/// <summary>A windowed game whose render stage, after a while, submits one compute kernel that keeps the GPU busy far longer than the device's loss limit.</summary>
public sealed class HangGame(bool handler) : GameDefinition
{
    public override string Name => "DeviceHangGame";

    public override void RegisterEntities(EntityRegistry registry)
    {
    }

    public override void Setup(World world)
    {
    }

    public override void DefineFonts(OneGame.Text.FontLibrary fonts)
    {
        using var stream = typeof(HangGame).Assembly.GetManifestResourceStream("fonts/NotoSans-Regular.ttf") ?? throw new InvalidOperationException("no font");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        fonts.Add(copy.ToArray());
    }

    public override void DefineScreens(ScreenSet screens) => screens.Add("main", game => Ui.Column(Ui.Label(() => "frame " + game.Frame)).Padding(Length.Px(16)));

    public override IRenderStage CreateRenderStage(HostResources resources) => new SpinStage(base.CreateRenderStage(resources));

    private bool _hooked;

    public override void OnEachFrame(GameInstance game)
    {
        if (handler && !_hooked)
        {
            _hooked = true;
            game.DeviceLost += info =>
            {
                Console.Error.WriteLine("handler: " + info.Reason);
                game.Platform.RequestQuit();
            };
        }
    }
}

internal sealed class SpinStage(IRenderStage inner) : IRenderStage, IDisposable
{
    private const int HangAtFrame = 90;
    private const double TargetMs = 12000;
    private int _frames;
    private GpuShader? _shader;
    private GpuPipelineLayout? _layout;
    private GpuComputePipeline? _pipeline;

    public string Name => inner.Name;

    public bool RequiresSrgb => inner.RequiresSrgb;

    public OneGame.Gpu.Graph.RenderGraph? Graph => inner.Graph;

    public void RenderToPixels(Span<byte> rgba, in FrameInfo frame) => inner.RenderToPixels(rgba, frame);

    public void PaintOver(Span<byte> rgba, in FrameInfo frame) => inner.PaintOver(rgba, frame);

    public void ReleaseTargets(GpuTexture? only) => inner.ReleaseTargets(only);

    public void Dispose()
    {
        (inner as IDisposable)?.Dispose();
        _pipeline?.Dispose();
        _shader?.Dispose();
        _layout?.Dispose();
    }

    public void Render(GpuDevice device, GpuTexture target, in FrameInfo frame)
    {
        inner.Render(device, target, frame);
        if (++_frames == HangAtFrame)
        {
            StartHang(device);
        }
    }

    private void StartHang(GpuDevice device)
    {
        var source = new ShaderSource(ShaderStage.Compute, Spin.CSMain.EntryPoint) { SpirV = Spin.CSMain.SpirV, Wgsl = Spin.CSMain.Wgsl, WgslEntryPoint = Spin.CSMain.WgslEntryPoint, Msl = Spin.CSMain.Msl, MslFunctionName = Spin.CSMain.MslFunctionName, Layout = Spin.CSMain.Layout };
        _layout = device.CreatePipelineLayout(ShaderLayouts.Bindings([Spin.CSMain.Layout]));
        _shader = device.CreateShader(source);
        _pipeline = device.CreateComputePipeline(new ComputePipelineDesc { Layout = _layout, Compute = _shader, Label = "spin" });
        using var args = device.CreateBuffer(new BufferDesc(16, BufferUsage.Storage | BufferUsage.CopyDestination));
        using var result = device.CreateBuffer(new BufferDesc(16, BufferUsage.Storage | BufferUsage.CopyDestination));
        using var group = device.CreateBindGroup(_layout, 0, [BindGroupEntry.ForBuffer(0, args), BindGroupEntry.ForBuffer(1, result)]);

        // How long 2^24 iterations take here, to size the real thing.
        var unit = Run(device, group, args, 1u << 24);
        var iterations = (uint)Math.Min(4_000_000_000L, (long)((1 << 24) * TargetMs / Math.Max(unit, 0.05)));
        Console.Error.WriteLine($"hang: 2^24 iterations took {unit:0.###} ms; spinning {iterations} iterations (about {TargetMs / 1000:0} s)");
        Submit(device, group, args, iterations);
    }

    private double Run(GpuDevice device, GpuBindGroup group, GpuBuffer args, uint iterations)
    {
        Submit(device, group, args, 1u << 12);
        device.WaitIdle();
        var sw = Stopwatch.StartNew();
        Submit(device, group, args, iterations);
        device.WaitIdle();
        return sw.Elapsed.TotalMilliseconds;
    }

    private void Submit(GpuDevice device, GpuBindGroup group, GpuBuffer args, uint iterations)
    {
        device.WriteBuffer(args, 0, BitConverter.GetBytes(iterations));
        var enc = device.BeginCommands();
        var pass = enc.BeginComputePass();
        pass.SetPipeline(_pipeline!);
        pass.SetBindGroup(0, group);
        pass.Dispatch(1);
        pass.EndPass();
        device.Submit(enc);
    }
}

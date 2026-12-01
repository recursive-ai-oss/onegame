using RecursiveAI.OneGpu;

namespace OneGame.Control.Tests;

/// <summary>
/// A graphics device whose every call meets a driver reset: it throws <see cref="GpuDeviceLostException"/> and counts the call, so a test can
/// check that nothing reaches the device after the game was told.
/// </summary>
internal sealed class FakeLostDevice : GpuDevice
{
    private int _calls;

    /// <summary>GPU calls made so far (the harmless property reads and Dispose are not counted).</summary>
    public int Calls => _calls;

    public override GpuAdapterInfo Adapter { get; } = new("fake adapter", AdapterKind.Software, 0, 0, "1.3.0");

    public override GpuBackend Backend => GpuBackend.Vulkan;

    public override GpuCapabilities Capabilities => default;

    private GpuDeviceLostException Reset([System.Runtime.CompilerServices.CallerMemberName] string call = "")
    {
        Interlocked.Increment(ref _calls);
        return new GpuDeviceLostException("the driver reset the device", "fake_" + call);
    }

    public override GpuCommandEncoder BeginCommands() => throw Reset();

    public override GpuBindGroup CreateBindGroup(GpuPipelineLayout layout, uint set, ReadOnlySpan<BindGroupEntry> entries) => throw Reset();

    public override GpuBuffer CreateBuffer(in BufferDesc desc) => throw Reset();

    public override GpuComputePipeline CreateComputePipeline(ComputePipelineDesc desc) => throw Reset();

    public override GpuGraphicsPipeline CreateGraphicsPipeline(GraphicsPipelineDesc desc) => throw Reset();

    public override GpuPipelineLayout CreatePipelineLayout(ReadOnlySpan<ResourceBinding> bindings, in PushConstantRange push) => throw Reset();

    public override GpuPipelineLayout CreatePipelineLayout(ReadOnlySpan<ResourceBinding> bindings) => throw Reset();

    public override GpuSampler CreateSampler(in SamplerDesc desc) => throw Reset();

    public override GpuShader CreateShader(ShaderStage stage, ReadOnlySpan<byte> code, string entryPoint) => throw Reset();

    public override GpuSwapchain CreateSwapchain(in SurfaceSource surface, in SwapchainDesc desc) => throw Reset();

    public override GpuTexture CreateTexture(in TextureDesc desc) => throw Reset();

    public override GpuTimestampSet CreateTimestampSet(uint count) => throw Reset();

    public override void Dispose()
    {
    }

    public override void ReadBuffer(GpuBuffer buffer, ulong offset, Span<byte> destination) => throw Reset();

    public override void ReadTexture(GpuTexture texture, uint mipLevel, uint layer, Span<byte> destination) => throw Reset();

    public override void Submit(GpuCommandEncoder commands) => throw Reset();

    public override string[] TakeValidationMessages() => [];

    public override bool TryReadTimestamps(GpuTimestampSet set, uint first, Span<ulong> destination) => throw Reset();

    public override void WaitIdle() => throw Reset();

    public override void WriteBuffer(GpuBuffer buffer, ulong offset, ReadOnlySpan<byte> data) => throw Reset();

    public override void WriteTexture(GpuTexture texture, in TextureRegion region, ReadOnlySpan<byte> data) => throw Reset();

    public override void WriteTexture(GpuTexture texture, uint mipLevel, uint layer, ReadOnlySpan<byte> data) => throw Reset();
}

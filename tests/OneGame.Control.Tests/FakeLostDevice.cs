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

    private GpuDeviceLostException Lost([System.Runtime.CompilerServices.CallerMemberName] string call = "")
    {
        Interlocked.Increment(ref _calls);
        return new GpuDeviceLostException("the driver reset the device", "fake_" + call);
    }

    public override GpuCommandEncoder BeginCommands() => throw Lost();

    public override GpuBindGroup CreateBindGroup(GpuPipelineLayout layout, uint set, ReadOnlySpan<BindGroupEntry> entries) => throw Lost();

    public override GpuBuffer CreateBuffer(in BufferDesc desc) => throw Lost();

    public override GpuComputePipeline CreateComputePipeline(ComputePipelineDesc desc) => throw Lost();

    public override GpuGraphicsPipeline CreateGraphicsPipeline(GraphicsPipelineDesc desc) => throw Lost();

    public override GpuPipelineLayout CreatePipelineLayout(ReadOnlySpan<ResourceBinding> bindings, in PushConstantRange push) => throw Lost();

    public override GpuPipelineLayout CreatePipelineLayout(ReadOnlySpan<ResourceBinding> bindings) => throw Lost();

    public override GpuSampler CreateSampler(in SamplerDesc desc) => throw Lost();

    public override GpuShader CreateShader(ShaderStage stage, ReadOnlySpan<byte> code, string entryPoint) => throw Lost();

    public override GpuSwapchain CreateSwapchain(in SurfaceSource surface, in SwapchainDesc desc) => throw Lost();

    public override GpuTexture CreateTexture(in TextureDesc desc) => throw Lost();

    public override GpuTimestampSet CreateTimestampSet(uint count) => throw Lost();

    public override void Dispose()
    {
    }

    public override void ReadBuffer(GpuBuffer buffer, ulong offset, Span<byte> destination) => throw Lost();

    public override void ReadTexture(GpuTexture texture, uint mipLevel, uint layer, Span<byte> destination) => throw Lost();

    public override void Submit(GpuCommandEncoder commands) => throw Lost();

    public override string[] TakeValidationMessages() => [];

    public override bool TryReadTimestamps(GpuTimestampSet set, uint first, Span<ulong> destination) => throw Lost();

    public override void WaitIdle() => throw Lost();

    public override void WriteBuffer(GpuBuffer buffer, ulong offset, ReadOnlySpan<byte> data) => throw Lost();

    public override void WriteTexture(GpuTexture texture, in TextureRegion region, ReadOnlySpan<byte> data) => throw Lost();

    public override void WriteTexture(GpuTexture texture, uint mipLevel, uint layer, ReadOnlySpan<byte> data) => throw Lost();
}

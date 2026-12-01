// Busy for a chosen number of dependent multiply-adds on one thread, then writes the result: a kernel that outlasts the device's loss limit
// but ends by itself, so the GPU always comes back.

[[vk::binding(0, 0)]] StructuredBuffer<uint> Args;
[[vk::binding(1, 0)]] RWStructuredBuffer<float> Result;

[shader("compute")]
[numthreads(1, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    float x = 1.0;
    uint n = Args[0];
    for (uint i = 0; i < n; i++)
    {
        x = x * 1.0000001 + 0.0000001;
    }

    Result[0] = x;
}

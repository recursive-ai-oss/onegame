// A lost WebGPU device reaches the game: its DeviceLost event fires once, the page keeps running, and the control channel answers
// device_lost for GPU operations (no AbortError, no timeout) while state operations still work. Run on the dev export of tests/WebGame:
//   CHROME_GPU_FLAGS='--enable-unsafe-webgpu --enable-features=Vulkan --use-angle=vulkan --ignore-gpu-blocklist --disable-vulkan-surface' \
//     DEVICE_LOSS_MODE=engine node run-page.mjs --root <export folder> --path '/index.html?control=page' --script device-loss-test.mjs
// DEVICE_LOSS_MODE picks how the loss is caused:
//   engine   the control operation device_lose (GameInstance.SimulateDeviceLoss; the device layer's own hook when it has one)
//   destroy  GPUDevice.destroy() on the page's real device (needs a device layer that watches device.lost)
//   crash    CDP Browser.crashGpuProcess, the browser losing its GPU process
let nextId = 1;
const mode = process.env.DEVICE_LOSS_MODE || 'engine';

export default async function ({ send, evalJs, sleep, logs }) {
  const call = async (name, args = {}) => {
    let reply;
    try { reply = JSON.parse(await evalJs(`__control(${JSON.stringify(JSON.stringify({ jsonrpc: '2.0', id: nextId++, method: 'tools/call', params: { name, arguments: args } }))})`)); } catch (e) { return { error: String(e.message || e) }; }
    if (reply.error) return { error: JSON.stringify(reply.error) };
    const text = reply.result.content[0].text;
    if (reply.result.isError) return { error: text };
    try { return JSON.parse(text); } catch { return { text }; }
  };
  const checks = [];
  const check = (name, ok, detail) => checks.push({ name, ok: !!ok, ...(ok ? {} : { detail }) });
  const frames = () => evalJs('window.__onegame.frames');
  const lostLines = () => logs.filter(l => /device-lost /.test(l));

  if (mode === 'destroy') {
    // Keep a handle on the device the page creates: wrap requestDevice before the game's script runs, then start the page over.
    await send('Page.enable');
    await send('Page.addScriptToEvaluateOnNewDocument', {
      source: `(() => { const g = navigator.gpu; if (!g) return; const orig = GPUAdapter.prototype.requestDevice;
        GPUAdapter.prototype.requestDevice = async function (...a) { const d = await orig.apply(this, a); window.__gpuDevice = d; return d; }; })();`,
    });
    await send('Page.reload');
  }

  for (let i = 0; i < 300 && !(await evalJs('window.__control && window.__onegame && window.__onegame.frames > 3').catch(() => false)); i++) await sleep(100);
  await evalJs(`__control(${JSON.stringify(JSON.stringify({ jsonrpc: '2.0', id: 0, method: 'initialize', params: { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'device-loss-test', version: '1' } } }))})`);

  const before = await call('capture_frame', { size: '160x100' });
  check('a capture works before the loss', before.width === 160 && !before.error, before);
  const info0 = await call('info');
  check('info reports no loss yet', !info0.error && info0.deviceLost === undefined, info0);
  check('no loss event yet', lostLines().length === 0, lostLines());

  if (mode === 'engine') {
    const lose = await call('device_lose');
    check('device_lose simulates the loss', lose.simulated === true && lose.deviceLost, lose);
  } else if (mode === 'destroy') {
    const ok = await evalJs('!!window.__gpuDevice && (window.__gpuDevice.destroy(), true)');
    check('the page device was destroyed', ok);
  } else if (mode === 'crash') {
    // The browser-level command: a page target may refuse it; then the check says so rather than passing.
    const r = await send('Browser.crashGpuProcess');
    check('the browser accepted crashGpuProcess', !r.error, r.error);
  }

  for (let i = 0; i < 100 && lostLines().length === 0; i++) await sleep(100);
  check('the game was told exactly once', lostLines().length === 1, lostLines());
  await sleep(500);
  check('and still exactly once after more frames', lostLines().length === 1, lostLines());

  const info = await call('info');
  check('info carries deviceLost with a backend and a message', info.deviceLost && info.deviceLost.backend === 'WebGpu' && info.deviceLost.message, info);

  const started = Date.now();
  const capture = await call('capture_frame', { size: '160x100' });
  check('a capture answers device_lost', capture.error && /"code":"device_lost"/.test(capture.error), capture);
  check('the answer is immediate, not a timeout', Date.now() - started < 2000, Date.now() - started);
  check('no browser abort text in the answer', capture.error && !/AbortError|aborted/i.test(capture.error), capture.error);
  const graph = await call('render_graph');
  check('render_graph answers device_lost too', graph.error && /"code":"device_lost"/.test(graph.error), graph);

  const f0 = await frames();
  const stepped = await call('step', { frames: 5 });
  check('step still works', !stepped.error && stepped.tick > 0, stepped);
  const state = await call('state_query', {});
  check('state_query still works', !state.error, state);
  await sleep(300);
  check('the page frame loop keeps running', (await frames()) > f0, f0);
  check('exactly one loss line at the end', lostLines().length === 1, lostLines());
  return { ok: checks.every(c => c.ok), mode, passed: checks.filter(c => c.ok).length, failed: checks.filter(c => !c.ok).length, checks };
}

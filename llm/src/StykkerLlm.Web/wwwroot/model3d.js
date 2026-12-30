// Kleiner Betrachter für die GLB-Dateien aus Bild zu 3D: drehen, zoomen, einfaches Licht. Ohne fremde Bibliothek, WebGL 2.
// Zeichnet nur, wenn sich etwas ändert (keine Endlosschleife, siehe docs/ui.md).
const VS = `#version 300 es
in vec3 p; in vec3 n; in vec2 t; uniform mat4 view, proj; uniform mat3 turn; out vec3 vn, vp; out vec2 vt;
void main(){ vec4 q = view * vec4(p, 1.); vp = q.xyz; vn = turn * n; vt = t; gl_Position = proj * q; }`;
const FS = `#version 300 es
precision highp float;
in vec3 vn, vp; in vec2 vt; uniform sampler2D base, mr; uniform vec4 color; uniform vec2 factor; out vec4 o;
vec3 light(vec3 n, vec3 v, vec3 l, vec3 c, vec3 dif, vec3 f0, float r){
  vec3 h = normalize(l + v); float nl = max(dot(n, l), 0.), nh = max(dot(n, h), 0.), a = max(r * r, .03), d = nh * nh * (a * a - 1.) + 1.;
  vec3 f = f0 + (1. - f0) * pow(1. - max(dot(h, v), 0.), 5.);
  return c * nl * (dif + f * min(a * a / (d * d) * .25, 6.));
}
void main(){
  vec3 n = normalize(vn), v = normalize(-vp); if (dot(n, v) < 0.) n = -n;
  vec3 b = pow(texture(base, vt).rgb, vec3(2.2)) * color.rgb; vec4 m = texture(mr, vt);
  float rough = clamp(m.g * factor.y, .08, 1.), metal = m.b * factor.x;
  vec3 dif = b * (1. - metal), f0 = mix(vec3(.04), b, metal);
  float up = n.y * .5 + .5, sky = reflect(-v, n).y * .5 + .5;
  vec3 c = dif * mix(vec3(.38), vec3(.85), up) + f0 * mix(vec3(.3), vec3(1.25), smoothstep(.15, .95, sky)) * (1. - .35 * rough);
  c += light(n, v, normalize(vec3(.5, .8, .7)), vec3(1.5), dif, f0, rough) + light(n, v, normalize(vec3(-.8, .2, .4)), vec3(.5), dif, f0, rough);
  o = vec4(pow(c / (1. + .25 * c), vec3(1. / 2.2)), 1.);
}`;

const sizes = { SCALAR: 1, VEC2: 2, VEC3: 3, VEC4: 4 }, arrays = { 5121: Uint8Array, 5123: Uint16Array, 5125: Uint32Array, 5126: Float32Array };

function parse(buffer) {
    const d = new DataView(buffer);
    if (d.getUint32(0, true) !== 0x46546C67) throw new Error('not a GLB file');
    const length = d.getUint32(12, true), json = JSON.parse(new TextDecoder().decode(new Uint8Array(buffer, 20, length)));
    return { json, bin: 20 + length + 8 };
}

async function texture(gl, glb, buffer, index) {
    const tex = gl.createTexture(), info = index === undefined ? null : glb.json.textures[index];
    const image = info && glb.json.images[info.extensions?.EXT_texture_webp?.source ?? info.source];
    let bitmap = null;
    if (image) {
        const view = glb.json.bufferViews[image.bufferView];
        bitmap = await createImageBitmap(new Blob([new Uint8Array(buffer, glb.bin + (view.byteOffset || 0), view.byteLength)], { type: image.mimeType }), { colorSpaceConversion: 'none', premultiplyAlpha: 'none' });
    }
    gl.bindTexture(gl.TEXTURE_2D, tex);
    if (bitmap) gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, bitmap);
    else gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([255, 255, 255, 255]));
    gl.generateMipmap(gl.TEXTURE_2D);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR);
    bitmap?.close();
    return tex;
}

function program(gl) {
    const p = gl.createProgram();
    for (const [type, text] of [[gl.VERTEX_SHADER, VS], [gl.FRAGMENT_SHADER, FS]]) {
        const s = gl.createShader(type); gl.shaderSource(s, text); gl.compileShader(s);
        if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(s) || 'shader');
        gl.attachShader(p, s);
    }
    ['p', 'n', 't'].forEach((name, i) => gl.bindAttribLocation(p, i, name));
    gl.linkProgram(p);
    if (!gl.getProgramParameter(p, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(p) || 'link');
    return p;
}

// Lädt url in das canvas. Das Ergebnis hat close(); es gibt den Grafikspeicher frei.
export async function show(canvas, url) {
    const stop = new AbortController(), on = (type, f, more) => canvas.addEventListener(type, f, { signal: stop.signal, ...more });
    const gl = canvas.getContext('webgl2', { antialias: true, alpha: true });
    if (!gl) throw new Error('no WebGL 2');
    let watch = null;
    const close = () => { stop.abort(); watch?.disconnect(); gl.getExtension('WEBGL_lose_context')?.loseContext(); };
    try {
        const reply = await fetch(url, { signal: stop.signal });
        if (!reply.ok) throw new Error('HTTP ' + reply.status);
        const buffer = await reply.arrayBuffer(), glb = parse(buffer), prog = program(gl);
        const at = Object.fromEntries(['view', 'proj', 'turn', 'base', 'mr', 'color', 'factor'].map(k => [k, gl.getUniformLocation(prog, k)]));
        const min = [Infinity, Infinity, Infinity], max = [-Infinity, -Infinity, -Infinity], parts = [];
        const read = i => {
            const a = glb.json.accessors[i], v = glb.json.bufferViews[a.bufferView];
            return new arrays[a.componentType](buffer, glb.bin + (v.byteOffset || 0) + (a.byteOffset || 0), a.count * sizes[a.type]);
        };
        for (const prim of glb.json.meshes.flatMap(m => m.primitives)) {
            const vao = gl.createVertexArray(), box = glb.json.accessors[prim.attributes.POSITION], index = read(prim.indices);
            gl.bindVertexArray(vao);
            ['POSITION', 'NORMAL', 'TEXCOORD_0'].forEach((name, i) => {
                if (prim.attributes[name] === undefined) return;
                gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
                gl.bufferData(gl.ARRAY_BUFFER, read(prim.attributes[name]), gl.STATIC_DRAW);
                gl.enableVertexAttribArray(i);
                gl.vertexAttribPointer(i, i === 2 ? 2 : 3, gl.FLOAT, false, 0, 0);
            });
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, gl.createBuffer());
            gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, index, gl.STATIC_DRAW);
            const pbr = glb.json.materials?.[prim.material]?.pbrMetallicRoughness || {};
            parts.push({
                vao, count: index.length, type: glb.json.accessors[prim.indices].componentType, color: pbr.baseColorFactor || [1, 1, 1, 1],
                factor: [pbr.metallicFactor ?? 1, pbr.roughnessFactor ?? 1],
                base: await texture(gl, glb, buffer, pbr.baseColorTexture?.index), mr: await texture(gl, glb, buffer, pbr.metallicRoughnessTexture?.index),
            });
            for (let k = 0; k < 3; k++) { min[k] = Math.min(min[k], box.min[k]); max[k] = Math.max(max[k], box.max[k]); }
        }
        const mid = min.map((v, k) => (v + max[k]) / 2), radius = Math.hypot(...min.map((v, k) => max[k] - v)) / 2 || 1;
        let yaw, pitch, zoom, due = false;
        const home = () => { yaw = .6; pitch = .3; zoom = 1; draw(); };

        function paint() {
            due = false;
            if (stop.signal.aborted || gl.isContextLost()) return;
            const scale = Math.min(devicePixelRatio || 1, 2), w = Math.max(1, Math.round(canvas.clientWidth * scale)), h = Math.max(1, Math.round(canvas.clientHeight * scale));
            if (canvas.width !== w || canvas.height !== h) { canvas.width = w; canvas.height = h; }
            const f = 1 / Math.tan(.35), aspect = w / h, dist = radius * 1.05 * Math.hypot(1, f) / Math.min(1, aspect) * zoom, near = Math.max(dist - radius * 1.2, radius * .01), far = dist + radius * 1.2;
            const cy = Math.cos(yaw), sy = Math.sin(yaw), cx = Math.cos(pitch), sx = Math.sin(pitch);
            const r = [cy, sx * sy, -cx * sy, 0, cx, sx, sy, -sx * cy, cx * cy];   // spaltenweise: erst um die Hochachse, dann kippen
            const move = [0, 1, 2].map(k => -(r[k] * mid[0] + r[3 + k] * mid[1] + r[6 + k] * mid[2]));
            gl.viewport(0, 0, w, h);
            gl.clearColor(0, 0, 0, 0);
            gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
            gl.enable(gl.DEPTH_TEST);
            gl.useProgram(prog);
            gl.uniformMatrix4fv(at.view, false, [r[0], r[1], r[2], 0, r[3], r[4], r[5], 0, r[6], r[7], r[8], 0, move[0], move[1], move[2] - dist, 1]);
            gl.uniformMatrix4fv(at.proj, false, [f / aspect, 0, 0, 0, 0, f, 0, 0, 0, 0, (far + near) / (near - far), -1, 0, 0, 2 * far * near / (near - far), 0]);
            gl.uniformMatrix3fv(at.turn, false, r);
            gl.uniform1i(at.base, 0); gl.uniform1i(at.mr, 1);
            for (const m of parts) {
                gl.uniform4fv(at.color, m.color); gl.uniform2fv(at.factor, m.factor);
                gl.activeTexture(gl.TEXTURE0); gl.bindTexture(gl.TEXTURE_2D, m.base);
                gl.activeTexture(gl.TEXTURE1); gl.bindTexture(gl.TEXTURE_2D, m.mr);
                gl.bindVertexArray(m.vao);
                gl.drawElements(gl.TRIANGLES, m.count, m.type, 0);
            }
        }
        function draw() { if (!due) { due = true; requestAnimationFrame(paint); } }

        const fingers = new Map(), gap = () => { const [a, b] = [...fingers.values()]; return Math.hypot(a[0] - b[0], a[1] - b[1]); };
        const zoomBy = k => { zoom = Math.min(4, Math.max(.25, zoom * k)); draw(); };
        on('pointerdown', e => { fingers.set(e.pointerId, [e.clientX, e.clientY]); canvas.setPointerCapture(e.pointerId); });
        on('pointermove', e => {
            const old = fingers.get(e.pointerId);
            if (!old) return;
            const before = fingers.size === 2 ? gap() : 0;
            fingers.set(e.pointerId, [e.clientX, e.clientY]);
            if (fingers.size === 2) { if (before > 0 && gap() > 0) zoomBy(before / gap()); return; }
            yaw += (e.clientX - old[0]) * .01;
            pitch = Math.min(1.55, Math.max(-1.55, pitch + (e.clientY - old[1]) * .01));
            draw();
        });
        for (const end of ['pointerup', 'pointercancel']) on(end, e => fingers.delete(e.pointerId));
        on('wheel', e => { e.preventDefault(); zoomBy(Math.exp(Math.sign(e.deltaY) * .12)); }, { passive: false });
        on('dblclick', home);
        watch = new ResizeObserver(draw);
        watch.observe(canvas);
        home();
        return { close };
    } catch (e) { close(); throw e; }
}

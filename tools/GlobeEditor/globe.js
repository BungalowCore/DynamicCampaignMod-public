// The globe: one WebGL2 picture drawn by a single shader (terrain from the game's heightmap, theatre edge, graticule, land sides,
// front line, hex grid, brush ring), and the orthographic maths the page shares with it. Nothing here runs per frame: draw() is
// called only when the view or the data changed.
'use strict';
const Globe = (() => {
  const RAD = Math.PI / 180, EARTH_KM = 6371.0088, CAP = 12;   // CAP: the front's distance field stops at 12 cell-picture pixels (0.6°)
  const view = { lat: 0, lon: 0, ppd: 10 };                    // centre, and CSS pixels per degree at the centre
  let canvas, gl, program, u = {}, dpr = 1, width = 0, height = 0;
  let terrain = null, cellsTex = null, ownerTex = null, frontTex = null;
  let theatre = null;                                          // { bounds, mercTop, mercBottom, scale, w, h, origin }
  const show = { sides: 1, grid: 1, graticule: 1, front: 1 };
  const brush = { lat: 0, lon: 0, km: 0 };
  let hover = 0;

  const VERTEX = `#version 300 es
in vec2 a; void main() { gl_Position = vec4(a, 0.0, 1.0); }`;

  const FRAGMENT = `#version 300 es
precision highp float;
precision highp int;
uniform vec2 uRes;
uniform float uR;
uniform vec3 uC;              // sin and cos of the centre's latitude, its longitude (rad)
uniform sampler2D uTerrain, uCells, uOwner, uFront;
uniform vec4 uBounds;         // latMin, latMax, lonMin, lonMax (degrees, continuous past 180)
uniform vec3 uMerc;           // the cell picture: Mercator top (deg), pixels per degree, 1 when there is one
uniform vec2 uCellSize;
uniform vec4 uOrigin;         // the hex grid's origin: sin, cos of its latitude, its longitude (rad), 1 when there is one
uniform vec4 uShow;           // land sides, hex grid, graticule, front line
uniform vec4 uBrush;          // the brush's centre as a unit vector, its radius (rad); 0 = no brush
uniform float uHover;
uniform vec3 uBlue, uRed;
out vec4 o;
const float PI = 3.141592653589793, CAP = ${CAP}.0, KM = ${EARTH_KM};

void main() {
  vec2 p = (gl_FragCoord.xy - 0.5 * uRes) / uR;
  float r2 = dot(p, p);
  float z = sqrt(max(0.0, 1.0 - r2));
  float sinLat = clamp(z * uC.x + p.y * uC.y, -1.0, 1.0);
  float lat = asin(sinLat), cosLat = cos(lat);
  float lon = uC.z + atan(p.x, z * uC.y - p.y * uC.x);
  float latd = degrees(lat), lond = degrees(lon);

  // The terrain. The longitude jumps by a whole turn somewhere: the texture's slope is taken from whichever copy has no jump here.
  float tu = lon / (2.0 * PI) + 0.5, tv = 0.5 - lat / PI;
  float ua = fract(tu), ub = fract(tu + 0.5);
  bool first = fwidth(ua) < fwidth(ub);
  vec2 dux = vec2(first ? dFdx(ua) : dFdx(ub), dFdx(tv)), duy = vec2(first ? dFdy(ua) : dFdy(ub), dFdy(tv));
  vec4 t = textureGrad(uTerrain, vec2(tu, tv), dux, duy);
  float shade = t.r * 2.0 - 1.0;
  float land = smoothstep(0.42, 0.58, t.a);
  vec3 sea = mix(vec3(0.286, 0.341, 0.420), vec3(0.212, 0.259, 0.333), t.b) * (1.0 + 0.16 * shade);
  vec3 ground = mix(vec3(0.243, 0.270, 0.226), vec3(0.400, 0.385, 0.335), t.g) * (1.0 + 0.62 * shade);
  vec3 col = mix(sea, ground, land);
  float coast = 1.0 - smoothstep(0.0, 1.0, abs(t.a - 0.5) / max(fwidth(t.a), 0.0001));
  col = mix(col, vec3(0.09, 0.11, 0.13), 0.30 * coast);

  // The theatre: darker outside, a hairline on its edge, a soft shadow inside it.
  float mid = 0.5 * (uBounds.z + uBounds.w);
  float lonc = mid + mod(lond - mid + 180.0, 360.0) - 180.0;
  float dEdge = min(min(latd - uBounds.x, uBounds.y - latd), min(lonc - uBounds.z, uBounds.w - lonc));
  float fEdge = max(fwidth(dEdge), 0.000001);
  bool inside = dEdge >= 0.0;

  // The land cells: whose ground it is, the front between the two sides, the hexes.
  float my = degrees(log(tan(PI * 0.25 + clamp(lat, -1.48, 1.48) * 0.5)));
  vec2 tx = vec2(lonc - uBounds.z, uMerc.x - my) * uMerc.y;
  float texelPx = 1.0 / max(0.000001, max(length(vec2(dFdx(tx.x), dFdy(tx.x))), length(vec2(dFdx(tx.y), dFdy(tx.y)))));
  int id = 0;
  float own = 0.0;
  ivec2 tc = ivec2(floor(tx));
  if (inside && uMerc.z > 0.5 && tc.x >= 0 && tc.y >= 0 && tc.x < int(uCellSize.x) && tc.y < int(uCellSize.y)) {
    vec4 c = texelFetch(uCells, tc, 0);
    id = int(c.r * 255.0 + 0.5) * 65536 + int(c.g * 255.0 + 0.5) * 256 + int(c.b * 255.0 + 0.5);
    if (id > 0)
      own = texelFetch(uOwner, ivec2(id % 1024, id / 1024), 0).r * 255.0;
  }
  if (own > 0.5) {
    vec2 f = texture(uFront, tx / uCellSize).rg * CAP;           // pixels to the nearest red ground, to the nearest blue ground
    vec3 side = own < 1.5 ? uBlue : uRed;
    float toFront = own < 1.5 ? f.r : f.g;
    col = mix(col, side, uShow.x * mix(0.34, 0.10, smoothstep(0.0, 6.0, toFront)));
    if (uShow.w > 0.5 && f.r < CAP * 0.95 && f.g < CAP * 0.95) {
      float sd = f.r - f.g;
      float d = (abs(sd) < 1.0 ? sd * 0.5 : sd - 0.5 * sign(sd)) * texelPx;   // screen pixels from the line, + on blue ground
      col = mix(col, side, 0.45 * (1.0 - smoothstep(0.0, 2.4, abs(sd))) * smoothstep(1.5, 6.0, texelPx));
      col = mix(col, side, 0.95 * (1.0 - smoothstep(0.5, 1.2, abs(abs(d) - 2.5))));
      col = mix(col, vec3(0.063, 0.078, 0.094), 0.86 * (1.0 - smoothstep(0.6, 1.3, abs(d))));
    }
  }
  if (id > 0 && uOrigin.w > 0.5 && uShow.y > 0.0) {
    float dl = lon - uOrigin.z;
    float cosc = uOrigin.x * sinLat + uOrigin.y * cosLat * cos(dl);
    float k = sqrt(2.0 / (1.0 + cosc)) * KM;
    vec2 xy = k * vec2(cosLat * sin(dl), uOrigin.y * sinLat - uOrigin.x * cosLat * cos(dl));
    float size = 25.0 / sqrt(3.0);
    float q = (sqrt(3.0) / 3.0 * xy.x - xy.y / 3.0) / size, r = (2.0 / 3.0 * xy.y) / size, s = -q - r;
    float rq = round(q), rr = round(r), rs = round(s);
    float dq = abs(rq - q), dr = abs(rr - r), ds = abs(rs - s);
    if (dq > dr && dq > ds) rq = -rr - rs; else if (dr > ds) rr = -rq - rs;
    vec2 d = abs(xy - vec2(size * sqrt(3.0) * (rq + rr / 2.0), size * 1.5 * rr));
    float edgePx = (12.5 - max(d.x, 0.5 * d.x + 0.8660254 * d.y)) * uR / KM;
    col = mix(col, vec3(0.86, 0.90, 0.94), uShow.y * 0.20 * (1.0 - smoothstep(0.3, 1.1, edgePx)));
    if (abs(float(id) - uHover) < 0.5)
      col = mix(col, vec3(1.0), 0.16);
  }

  if (!inside)
    col = mix(col, vec3(0.035, 0.047, 0.075), 0.55);
  else
    col *= 1.0 - 0.34 * (1.0 - smoothstep(0.0, 2.3, dEdge));

  // The graticule, every ten degrees.
  float gLat = abs(fract(latd / 10.0 + 0.5) - 0.5) * 10.0;
  float la = fract(lond / 360.0), lb = fract(lond / 360.0 + 0.5);
  float fLon = max(min(fwidth(la), fwidth(lb)) * 360.0, 0.000001);
  float lonStep = abs(latd) > 70.0 ? 30.0 : 10.0;                 // (the meridians thin out towards the poles)
  float gLon = abs(fract(lond / lonStep + 0.5) - 0.5) * lonStep;
  float grat = max(1.0 - smoothstep(0.4, 1.2, gLat / max(fwidth(latd), 0.000001)),
                   abs(latd) < 88.0 ? 1.0 - smoothstep(0.4, 1.2, gLon / fLon) : 0.0);
  col = mix(col, vec3(0.78, 0.82, 0.86), 0.085 * uShow.z * grat);

  if (abs(dEdge) < 2.0)
    col = mix(col, vec3(0.784, 0.816, 0.847), 0.45 * (1.0 - smoothstep(0.5, 1.5, abs(dEdge) / fEdge)));

  if (uBrush.w > 0.0) {
    vec3 n = vec3(cosLat * cos(lon), sinLat, cosLat * sin(lon));
    float ring = (acos(clamp(dot(n, uBrush.xyz), -1.0, 1.0)) - uBrush.w) * uR;
    col = mix(col, vec3(0.94, 0.63, 0.19), 0.9 * (1.0 - smoothstep(0.6, 1.5, abs(ring))));
  }

  col *= mix(0.62, 1.0, pow(z, 0.4));                                                       // the limb falls away
  col *= 1.0 - smoothstep(uR - 1.5, uR, length(gl_FragCoord.xy - 0.5 * uRes));              // and space is black
  o = vec4(col, 1.0);
}`;

  function compile(type, source) {
    const shader = gl.createShader(type);
    gl.shaderSource(shader, source);
    gl.compileShader(shader);
    if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS))
      throw new Error(gl.getShaderInfoLog(shader));
    return shader;
  }

  function init(element) {
    canvas = element;
    gl = canvas.getContext('webgl2', { antialias: false, alpha: false });
    if (!gl)
      throw new Error('This browser has no WebGL2.');
    program = gl.createProgram();
    gl.attachShader(program, compile(gl.VERTEX_SHADER, VERTEX));
    gl.attachShader(program, compile(gl.FRAGMENT_SHADER, FRAGMENT));
    gl.linkProgram(program);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS))
      throw new Error(gl.getProgramInfoLog(program));
    gl.useProgram(program);
    for (const name of ['uRes', 'uR', 'uC', 'uTerrain', 'uCells', 'uOwner', 'uFront', 'uBounds', 'uMerc', 'uCellSize', 'uOrigin', 'uShow', 'uBrush', 'uHover', 'uBlue', 'uRed'])
      u[name] = gl.getUniformLocation(program, name);
    const quad = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, quad);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
    const a = gl.getAttribLocation(program, 'a');
    gl.enableVertexAttribArray(a);
    gl.vertexAttribPointer(a, 2, gl.FLOAT, false, 0, 0);
    gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
    // (Until the heightmap is in: a flat sea.)
    terrain = texture(1, 1, new Uint8Array([128, 0, 128, 0]), gl.RGBA8, gl.RGBA, gl.LINEAR);
    cellsTex = texture(1, 1, new Uint8Array(4), gl.RGBA8, gl.RGBA, gl.NEAREST);
    ownerTex = texture(1, 1, new Uint8Array(4), gl.RGBA8, gl.RGBA, gl.NEAREST);
    frontTex = texture(1, 1, new Uint8Array([255, 255]), gl.RG8, gl.RG, gl.LINEAR);
  }

  function texture(w, h, pixels, internal, format, filter) {
    const t = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, t);
    gl.texImage2D(gl.TEXTURE_2D, 0, internal, w, h, 0, format, gl.UNSIGNED_BYTE, pixels);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, filter);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, filter);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    return t;
  }

  // The game's heightmap (7200 x 3600 metres, row 0 at 90 N, column 0 at 180 W) as the globe's terrain: relief shading lit from the
  // north-west, land height, sea depth and the land itself, each in one channel so the picture stays smooth at every zoom.
  function setHeightmap(heights) {
    const W = 7200, H = 3600, out = new Uint8Array(W * H * 4);
    for (let y = 0; y < H; y++) {
      // (Towards the poles the heightmap's columns crowd together and its noise would shade as spokes: the relief fades out there.)
      const cos = Math.max(0.05, Math.cos((90 - (y + 0.5) * 0.05) * RAD)), calm = Math.min(1, cos / 0.3) ** 2;
      const up = (y > 0 ? y - 1 : y) * W, down = (y < H - 1 ? y + 1 : y) * W, row = y * W;
      const kx = calm / (2 * 5566 * cos), ky = calm / (2 * 5566);
      for (let x = 0; x < W; x++) {
        const h = heights[row + x];
        const east = heights[row + (x < W - 1 ? x + 1 : 0)], west = heights[row + (x > 0 ? x - 1 : W - 1)];
        const s = ((east - west) * kx - (heights[up + x] - heights[down + x]) * ky) * (h > 0 ? 9 : 5);
        const i = (row + x) * 4;
        out[i] = 128 + 127 * s / (1 + Math.abs(s));
        out[i + 1] = h > 0 ? 255 * Math.sqrt(Math.min(h, 4000) / 4000) : 0;
        out[i + 2] = h > 0 ? 0 : 255 * Math.sqrt(Math.min(-h, 6000) / 6000);
        out[i + 3] = h > 0 ? 255 : 0;
      }
    }
    gl.deleteTexture(terrain);
    terrain = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, terrain);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, W, H, 0, gl.RGBA, gl.UNSIGNED_BYTE, out);
    gl.generateMipmap(gl.TEXTURE_2D);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.REPEAT);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    const sharp = gl.getExtension('EXT_texture_filter_anisotropic');
    if (sharp)
      gl.texParameterf(gl.TEXTURE_2D, sharp.TEXTURE_MAX_ANISOTROPY_EXT, Math.min(8, gl.getParameter(sharp.MAX_TEXTURE_MAX_ANISOTROPY_EXT)));
  }

  // The theatre and its land cells. cells: { w, h, scale, index: Int32Array (cell + 1 per pixel, Mercator), origin: [lat, lon] } or null.
  function setTheatre(bounds, cells) {
    theatre = { bounds, cells, mercTop: mercator(bounds.latMax) };
    if (!cells)
      return;
    const bytes = new Uint8Array(cells.w * cells.h * 4);
    for (let i = 0; i < cells.index.length; i++) {
      const v = cells.index[i];
      bytes[i * 4] = v >> 16;
      bytes[i * 4 + 1] = (v >> 8) & 255;
      bytes[i * 4 + 2] = v & 255;
    }
    gl.deleteTexture(cellsTex);
    cellsTex = texture(cells.w, cells.h, bytes, gl.RGBA8, gl.RGBA, gl.NEAREST);
    gl.deleteTexture(frontTex);
    frontTex = texture(cells.w, cells.h, null, gl.RG8, gl.RG, gl.LINEAR);
    theatre.front = new Uint8Array(cells.w * cells.h * 2).fill(255);
  }

  // Who holds each cell (0 nobody, 1 blue, 2 red), then the front's distance field for the pixels in the box (the whole picture
  // when there is none). The field is why the line and the tint cost nothing to draw: the shader only reads it.
  function setOwners(owner, box) {
    const cells = theatre.cells, rows = Math.ceil((owner.length + 1) / 1024);
    const table = new Uint8Array(1024 * rows * 4);
    for (let i = 0; i < owner.length; i++)
      table[(i + 1) * 4] = owner[i];
    gl.deleteTexture(ownerTex);
    ownerTex = texture(1024, rows, table, gl.RGBA8, gl.RGBA, gl.NEAREST);

    // (A box is worked out with a margin twice the field's reach and only its middle is kept: beyond the reach the field is flat.)
    const x0 = box ? Math.max(0, box.x0 - 2 * CAP) : 0, y0 = box ? Math.max(0, box.y0 - 2 * CAP) : 0;
    const x1 = box ? Math.min(cells.w, box.x1 + 2 * CAP) : cells.w, y1 = box ? Math.min(cells.h, box.y1 + 2 * CAP) : cells.h;
    const w = x1 - x0, h = y1 - y0, far = CAP * 3;
    const out = new Uint8Array(w * h * 2);
    // (Distances run over the land only: two coasts facing each other across water are not a front.)
    const sea = new Uint8Array(w * h);
    for (let y = 0; y < h; y++)
      for (let x = 0; x < w; x++)
        sea[y * w + x] = cells.index[(y + y0) * cells.w + x + x0] > 0 ? 0 : 1;
    for (let side = 0; side < 2; side++) {             // 0: distance to red ground, 1: distance to blue ground
      const d = new Uint8Array(w * h);
      const wanted = side === 0 ? 2 : 1;
      for (let y = 0; y < h; y++)
        for (let x = 0; x < w; x++) {
          const cell = cells.index[(y + y0) * cells.w + x + x0];
          d[y * w + x] = cell > 0 && owner[cell - 1] === wanted ? 0 : far;
        }
      for (let y = 0; y < h; y++)                      // (chamfer 3-4, down then up)
        for (let x = 0; x < w; x++) {
          const i = y * w + x;
          if (sea[i]) continue;
          let v = d[i];
          if (x > 0 && d[i - 1] + 3 < v) v = d[i - 1] + 3;
          if (y > 0) {
            if (d[i - w] + 3 < v) v = d[i - w] + 3;
            if (x > 0 && d[i - w - 1] + 4 < v) v = d[i - w - 1] + 4;
            if (x < w - 1 && d[i - w + 1] + 4 < v) v = d[i - w + 1] + 4;
          }
          d[i] = v;
        }
      for (let y = h - 1; y >= 0; y--)
        for (let x = w - 1; x >= 0; x--) {
          const i = y * w + x;
          if (sea[i]) { out[i * 2 + side] = 255; continue; }
          let v = d[i];
          if (x < w - 1 && d[i + 1] + 3 < v) v = d[i + 1] + 3;
          if (y < h - 1) {
            if (d[i + w] + 3 < v) v = d[i + w] + 3;
            if (x < w - 1 && d[i + w + 1] + 4 < v) v = d[i + w + 1] + 4;
            if (x > 0 && d[i + w - 1] + 4 < v) v = d[i + w - 1] + 4;
          }
          d[i] = v;
          out[i * 2 + side] = Math.min(255, v * 255 / far);
        }
    }
    const kx0 = box ? Math.max(0, box.x0 - CAP) : 0, ky0 = box ? Math.max(0, box.y0 - CAP) : 0;
    const kx1 = box ? Math.min(cells.w, box.x1 + CAP) : cells.w, ky1 = box ? Math.min(cells.h, box.y1 + CAP) : cells.h;
    const kw = kx1 - kx0, kh = ky1 - ky0, keep = new Uint8Array(kw * kh * 2);
    for (let y = 0; y < kh; y++)
      keep.set(out.subarray(((y + ky0 - y0) * w + kx0 - x0) * 2, ((y + ky0 - y0) * w + kx1 - x0) * 2), y * kw * 2);
    gl.bindTexture(gl.TEXTURE_2D, frontTex);
    gl.texSubImage2D(gl.TEXTURE_2D, 0, kx0, ky0, kw, kh, gl.RG, gl.UNSIGNED_BYTE, keep);
  }

  function resize() {
    dpr = window.devicePixelRatio || 1;
    width = canvas.clientWidth;
    height = canvas.clientHeight;
    canvas.width = Math.round(width * dpr);
    canvas.height = Math.round(height * dpr);
    gl.viewport(0, 0, canvas.width, canvas.height);
  }

  const radius = () => view.ppd * 180 / Math.PI;      // the globe's radius in CSS pixels
  const mercator = lat => Math.log(Math.tan(Math.PI / 4 + lat * Math.PI / 360)) * 180 / Math.PI;

  function draw() {
    const b = theatre ? theatre.bounds : { latMin: -90, latMax: 90, lonMin: -180, lonMax: 180 }, cells = theatre && theatre.cells;
    gl.uniform2f(u.uRes, canvas.width, canvas.height);
    gl.uniform1f(u.uR, radius() * dpr);
    gl.uniform3f(u.uC, Math.sin(view.lat * RAD), Math.cos(view.lat * RAD), view.lon * RAD);
    gl.uniform4f(u.uBounds, b.latMin, b.latMax, b.lonMin, b.lonMax);
    gl.uniform3f(u.uMerc, theatre ? theatre.mercTop : 0, cells ? cells.scale : 1, cells ? 1 : 0);
    gl.uniform2f(u.uCellSize, cells ? cells.w : 1, cells ? cells.h : 1);
    if (cells)
      gl.uniform4f(u.uOrigin, Math.sin(cells.origin[0] * RAD), Math.cos(cells.origin[0] * RAD), cells.origin[1] * RAD, 1);
    else
      gl.uniform4f(u.uOrigin, 0, 1, 0, 0);
    // (The hexes come in as they grow past 5 px across, 25 km each.)
    const hexPx = 25 / 111.2 * view.ppd;
    gl.uniform4f(u.uShow, show.sides, show.grid * Math.max(0, Math.min(1, (hexPx - 5) / 6)), show.graticule, show.front);
    const bl = brush.lat * RAD, bo = brush.lon * RAD;
    gl.uniform4f(u.uBrush, Math.cos(bl) * Math.cos(bo), Math.sin(bl), Math.cos(bl) * Math.sin(bo), brush.km / EARTH_KM);
    gl.uniform1f(u.uHover, hover);
    gl.uniform3f(u.uBlue, 0x80 / 255, 0xE0 / 255, 1);
    gl.uniform3f(u.uRed, 1, 0x80 / 255, 0x80 / 255);
    [terrain, cellsTex, ownerTex, frontTex].forEach((t, i) => {
      gl.activeTexture(gl.TEXTURE0 + i);
      gl.bindTexture(gl.TEXTURE_2D, t);
    });
    gl.uniform1i(u.uTerrain, 0);
    gl.uniform1i(u.uCells, 1);
    gl.uniform1i(u.uOwner, 2);
    gl.uniform1i(u.uFront, 3);
    gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
  }

  // A place to the screen (CSS pixels). out = [x, y, depth]: depth > 0 on the near side.
  function project(lat, lon, out) {
    const f = lat * RAD, dl = (lon - view.lon) * RAD, s0 = Math.sin(view.lat * RAD), c0 = Math.cos(view.lat * RAD);
    const sf = Math.sin(f), cf = Math.cos(f), cd = Math.cos(dl), r = radius();
    out[0] = width / 2 + r * cf * Math.sin(dl);
    out[1] = height / 2 - r * (c0 * sf - s0 * cf * cd);
    out[2] = s0 * sf + c0 * cf * cd;
    return out;
  }

  // The screen to a place, null in space. The longitude comes back near the view's own.
  function unproject(x, y) {
    const r = radius(), px = (x - width / 2) / r, py = (height / 2 - y) / r, r2 = px * px + py * py;
    if (r2 >= 1)
      return null;
    const z = Math.sqrt(1 - r2), s0 = Math.sin(view.lat * RAD), c0 = Math.cos(view.lat * RAD);
    return { lat: Math.asin(Math.max(-1, Math.min(1, z * s0 + py * c0))) / RAD, lon: view.lon + Math.atan2(px, z * c0 - py * s0) / RAD };
  }

  // Turns the globe so that this place sits under this point of the screen (dragging, and zooming on the pointer).
  function bring(place, x, y) {
    for (let i = 0; i < 4; i++) {
      const now = unproject(x, y);
      if (!now)
        return;
      view.lon += place.lon - now.lon;
      view.lat = Math.max(-89, Math.min(89, view.lat + place.lat - now.lat));
    }
    view.lon = ((view.lon + 540) % 360) - 180;
  }

  const smallest = () => 0.46 * Math.min(width, height) * Math.PI / 180;     // the whole globe on screen
  function zoom(factor, x, y) {
    const place = unproject(x, y);
    view.ppd = Math.max(smallest(), Math.min(220, view.ppd * factor));
    if (place)
      bring(place, x, y);
  }

  // The cell picture's pixel under a place, for the page's own lookups (the shader does the same sum).
  function cellPixel(lat, lonContinuous) {
    const c = theatre && theatre.cells;
    if (!c)
      return -1;
    const x = Math.floor((lonContinuous - theatre.bounds.lonMin) * c.scale), y = Math.floor((theatre.mercTop - mercator(lat)) * c.scale);
    return x < 0 || y < 0 || x >= c.w || y >= c.h ? -1 : y * c.w + x;
  }

  return { init, resize, draw, project, unproject, bring, zoom, smallest, setHeightmap, setTheatre, setOwners, cellPixel, mercator, view, show, brush,
           setHover: v => { hover = v; }, size: () => [width, height], RAD, EARTH_KM, CAP };
})();

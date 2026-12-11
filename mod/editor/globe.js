// The globe: one WebGL2 picture drawn by a single shader (terrain from the game's heightmap, theatre edge, graticule, land sides,
// front line, hex grid, brush ring), and the orthographic maths the page shares with it. Nothing here runs per frame: draw() is
// called only when the view or the data changed.
//
// The land cells come from the host as a window of the heightmap's own grid (0.05 degrees a pixel, row 0 at 90 N, column 0 at
// 180 W, columns running on past 180 for a theatre across the date line), each pixel the cell's index + 1. The shader, the front's
// distance field and the page's own lookups (maps.js) all read that one picture the same way.

const RAD = Math.PI / 180, EARTH_KM = 6371.0088, CAP = 12;   // CAP: the front's distance field stops 12 land pixels (0.6° of latitude) out
const LAND_DEG = 0.05;
const view = { lat: 0, lon: 0, ppd: 10 };                    // centre, and CSS pixels per degree at the centre
let canvas, gl, program, u = {}, dpr = 1, width = 0, height = 0;
let terrain = null, cellsTex = null, ownerTex = null, frontTex = null;
let theatre = null;                                          // { bounds, cells: { rows, cols, row0, col0, index, origin } or null }
let ownerTable = null, ownerRows = 0;
const show = { sides: 1, grid: 1, graticule: 1, front: 1, redFirst: 0 };
const brush = { lat: 0, lon: 0, km: 0 };
let hover = 0;

const VERTEX = `#version 300 es
in vec2 a; void main() { gl_Position = vec4(a, 0.0, 1.0); }`;

const FRAGMENT = `#version 300 es
precision highp float;
precision highp int;
precision highp usampler2D;
uniform vec2 uRes;
uniform float uR;
uniform vec3 uC;              // sin and cos of the centre's latitude, its longitude (rad)
uniform sampler2D uTerrain, uOwner, uFront;
uniform usampler2D uCells;
uniform vec4 uBounds;         // latMin, latMax, lonMin, lonMax (degrees, continuous past 180)
uniform vec4 uWin;            // the land window on the heightmap's grid: first row, first column, rows, columns (0.05° pixels)
uniform float uHasCells;
uniform vec4 uOrigin;         // the hex grid's origin: sin, cos of its latitude, its longitude (rad), 1 when there is one
uniform vec4 uShow;           // land sides, hex grid, graticule, front line
uniform vec4 uBrush;          // the brush's centre as a unit vector, its radius (rad); 0 = no brush
uniform float uHover;
uniform vec3 uBlue, uRed;
out vec4 o;
const float PI = 3.141592653589793, CAP = ${CAP}.0, KM = ${EARTH_KM}, LAND_DEG = ${LAND_DEG};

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

  // The land cells: whose ground it is, the front between the two sides, the hexes. The front's distances are counted in land
  // pixels of latitude (a pixel of longitude is narrower by the cosine), so its screen size is read off the rows alone.
  vec2 tx = vec2((lonc + 180.0) / LAND_DEG - uWin.y, (90.0 - latd) / LAND_DEG - uWin.x);
  float texelPx = 1.0 / max(0.000001, length(vec2(dFdx(tx.y), dFdy(tx.y))));
  int id = 0;
  float own = 0.0;
  ivec2 tc = ivec2(floor(tx));
  if (inside && uHasCells > 0.5 && tc.x >= 0 && tc.y >= 0 && tc.x < int(uWin.w) && tc.y < int(uWin.z)) {
    id = int(texelFetch(uCells, tc, 0).r);
    if (id > 0)
      own = texelFetch(uOwner, ivec2(id % 1024, id / 1024), 0).r * 255.0;
  }
  if (own > 0.5) {
    vec2 f = texture(uFront, tx / uWin.wz).rg * CAP;           // pixels to the nearest red ground, to the nearest blue ground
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
    throw new Error('This browser has no WebGL2: the editor needs it to draw the globe.');
  program = gl.createProgram();
  gl.attachShader(program, compile(gl.VERTEX_SHADER, VERTEX));
  gl.attachShader(program, compile(gl.FRAGMENT_SHADER, FRAGMENT));
  gl.linkProgram(program);
  if (!gl.getProgramParameter(program, gl.LINK_STATUS))
    throw new Error(gl.getProgramInfoLog(program));
  gl.useProgram(program);
  for (const name of ['uRes', 'uR', 'uC', 'uTerrain', 'uCells', 'uOwner', 'uFront', 'uBounds', 'uWin', 'uHasCells', 'uOrigin', 'uShow', 'uBrush', 'uHover', 'uBlue', 'uRed'])
    u[name] = gl.getUniformLocation(program, name);
  const quad = gl.createBuffer();
  gl.bindBuffer(gl.ARRAY_BUFFER, quad);
  gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
  const a = gl.getAttribLocation(program, 'a');
  gl.enableVertexAttribArray(a);
  gl.vertexAttribPointer(a, 2, gl.FLOAT, false, 0, 0);
  gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
  // (Until the heightmap is in: a flat sea. Until the land is in: no cells.)
  terrain = texture(1, 1, new Uint8Array([128, 0, 128, 0]), gl.RGBA8, gl.RGBA, gl.LINEAR);
  cellsTex = texture(1, 1, new Uint16Array(1), gl.R16UI, gl.RED_INTEGER, gl.NEAREST, gl.UNSIGNED_SHORT);
  ownerTex = texture(1, 1, new Uint8Array(1), gl.R8, gl.RED, gl.NEAREST);
  frontTex = texture(1, 1, new Uint8Array([255, 255]), gl.RG8, gl.RG, gl.LINEAR);
}

function texture(w, h, pixels, internal, format, filter, type) {
  const t = gl.createTexture();
  gl.bindTexture(gl.TEXTURE_2D, t);
  gl.texImage2D(gl.TEXTURE_2D, 0, internal, w, h, 0, format, type || gl.UNSIGNED_BYTE, pixels);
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

// The theatre and its land cells. cells: { rows, cols, row0, col0, index: Uint16Array (cell + 1 per pixel), origin: [lat, lon] } or
// null; col0 already moved by whole turns to the theatre's own longitudes (maps.js).
function setTheatre(bounds, cells) {
  theatre = { bounds, cells };
  if (!cells)
    return;
  const max = gl.getParameter(gl.MAX_TEXTURE_SIZE);
  if (cells.cols > max || cells.rows > max)
    throw new Error(`The land map is ${cells.cols} x ${cells.rows} pixels, more than this graphics card takes (${max}).`);
  gl.deleteTexture(cellsTex);
  cellsTex = texture(cells.cols, cells.rows, cells.index, gl.R16UI, gl.RED_INTEGER, gl.NEAREST, gl.UNSIGNED_SHORT);
  gl.deleteTexture(frontTex);
  frontTex = texture(cells.cols, cells.rows, null, gl.RG8, gl.RG, gl.LINEAR);
}

// Who holds each cell (0 nobody, 1 blue, 2 red), then the front's distance field for the pixels in the box ({ x0, y0, x1, y1 } in
// land pixels; the whole picture when there is none). The field is why the line and the tint cost nothing to draw: the shader only
// reads it.
function setOwners(owner, box) {
  const cells = theatre && theatre.cells;
  if (!cells)
    return;
  const rows = Math.ceil((owner.length + 1) / 1024);
  if (rows !== ownerRows) {
    ownerRows = rows;
    ownerTable = new Uint8Array(1024 * rows);
    gl.deleteTexture(ownerTex);
    ownerTex = texture(1024, rows, ownerTable, gl.R8, gl.RED, gl.NEAREST);
  }
  for (let i = 0; i < owner.length; i++)
    ownerTable[i + 1] = owner[i];
  gl.bindTexture(gl.TEXTURE_2D, ownerTex);
  gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, 1024, rows, gl.RED, gl.UNSIGNED_BYTE, ownerTable);

  const W = cells.cols, H = cells.rows, index = cells.index;
  const cosRow = y => Math.max(0.05, Math.cos((90 - (cells.row0 + y + 0.5) * LAND_DEG) * RAD));
  // (A box is worked out with a margin twice the field's reach and only its middle is kept: beyond the reach the field is flat. The
  // reach is in rows; in columns it is wider by the narrowest row's cosine, which is always one of the box's two ends.)
  const y0 = box ? Math.max(0, box.y0 - 2 * CAP) : 0, y1 = box ? Math.min(H, box.y1 + 2 * CAP) : H;
  if (y1 <= y0)
    return;
  const narrow = Math.min(cosRow(y0), cosRow(y1 - 1)), mx = Math.ceil(2 * CAP / narrow);
  const x0 = box ? Math.max(0, box.x0 - mx) : 0, x1 = box ? Math.min(W, box.x1 + mx) : W;
  if (x1 <= x0)
    return;
  const w = x1 - x0, h = y1 - y0, far = CAP * 3;
  const out = new Uint8Array(w * h * 2);
  // (Distances run over the land only: two coasts facing each other across water are not a front.)
  const sea = new Uint8Array(w * h);
  for (let y = 0; y < h; y++)
    for (let x = 0; x < w; x++)
      sea[y * w + x] = index[(y + y0) * W + x + x0] > 0 ? 0 : 1;
  // (Chamfer steps in thirds of a row: a step along a row is shorter by the row's cosine, a diagonal step by Pythagoras.)
  const hx = new Float32Array(h), hd = new Float32Array(h);
  for (let y = 0; y < h; y++) {
    const c = cosRow(y + y0);
    hx[y] = 3 * c;
    hd[y] = 3 * Math.sqrt(c * c + 1);
  }
  const d = new Float32Array(w * h);
  for (let side = 0; side < 2; side++) {             // 0: distance to red ground, 1: distance to blue ground
    const wanted = side === 0 ? 2 : 1;
    for (let y = 0; y < h; y++)
      for (let x = 0; x < w; x++) {
        const cell = index[(y + y0) * W + x + x0];
        d[y * w + x] = cell > 0 && owner[cell - 1] === wanted ? 0 : far;
      }
    for (let y = 0; y < h; y++) {                    // (down, then up)
      const a = hx[y], b = hd[y];
      for (let x = 0; x < w; x++) {
        const i = y * w + x;
        if (sea[i]) continue;
        let v = d[i];
        if (x > 0 && d[i - 1] + a < v) v = d[i - 1] + a;
        if (y > 0) {
          if (d[i - w] + 3 < v) v = d[i - w] + 3;
          if (x > 0 && d[i - w - 1] + b < v) v = d[i - w - 1] + b;
          if (x < w - 1 && d[i - w + 1] + b < v) v = d[i - w + 1] + b;
        }
        d[i] = v;
      }
    }
    for (let y = h - 1; y >= 0; y--) {
      const a = hx[y], b = hd[y];
      for (let x = w - 1; x >= 0; x--) {
        const i = y * w + x;
        if (sea[i]) { out[i * 2 + side] = 255; continue; }
        let v = d[i];
        if (x < w - 1 && d[i + 1] + a < v) v = d[i + 1] + a;
        if (y < h - 1) {
          if (d[i + w] + 3 < v) v = d[i + w] + 3;
          if (x < w - 1 && d[i + w + 1] + b < v) v = d[i + w + 1] + b;
          if (x > 0 && d[i + w - 1] + b < v) v = d[i + w - 1] + b;
        }
        d[i] = v;
        out[i * 2 + side] = Math.min(255, v * 255 / far);
      }
    }
  }
  const kmx = Math.ceil(CAP / narrow);
  const kx0 = box ? Math.max(0, box.x0 - kmx) : 0, ky0 = box ? Math.max(0, box.y0 - CAP) : 0;
  const kx1 = box ? Math.min(W, box.x1 + kmx) : W, ky1 = box ? Math.min(H, box.y1 + CAP) : H;
  const kw = kx1 - kx0, kh = ky1 - ky0;
  if (kw <= 0 || kh <= 0)
    return;
  const keep = new Uint8Array(kw * kh * 2);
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

function draw() {
  const b = theatre ? theatre.bounds : { latMin: -90, latMax: 90, lonMin: -180, lonMax: 180 }, cells = theatre && theatre.cells;
  gl.uniform2f(u.uRes, canvas.width, canvas.height);
  gl.uniform1f(u.uR, radius() * dpr);
  gl.uniform3f(u.uC, Math.sin(view.lat * RAD), Math.cos(view.lat * RAD), view.lon * RAD);
  gl.uniform4f(u.uBounds, b.latMin, b.latMax, b.lonMin, b.lonMax);
  gl.uniform4f(u.uWin, cells ? cells.row0 : 0, cells ? cells.col0 : 0, cells ? cells.rows : 1, cells ? cells.cols : 1);
  gl.uniform1f(u.uHasCells, cells ? 1 : 0);
  if (cells && cells.origin)
    gl.uniform4f(u.uOrigin, Math.sin(cells.origin[0] * RAD), Math.cos(cells.origin[0] * RAD), cells.origin[1] * RAD, 1);
  else
    gl.uniform4f(u.uOrigin, 0, 1, 0, 0);
  // (The hexes come in as they grow past 5 px across, 25 km each.)
  const hexPx = 25 / 111.2 * view.ppd;
  gl.uniform4f(u.uShow, show.sides, show.grid * Math.max(0, Math.min(1, (hexPx - 5) / 6)), show.graticule, show.front);
  const bl = brush.lat * RAD, bo = brush.lon * RAD;
  gl.uniform4f(u.uBrush, Math.cos(bl) * Math.cos(bo), Math.sin(bl), Math.cos(bl) * Math.sin(bo), brush.km / EARTH_KM);
  gl.uniform1f(u.uHover, hover);
  // (uBlue is the first side's ground, uRed the second's: a campaign listing red first swaps them.)
  const blue = [0x80 / 255, 0xE0 / 255, 1], red = [1, 0x80 / 255, 0x80 / 255];
  gl.uniform3fv(u.uBlue, show.redFirst ? red : blue);
  gl.uniform3fv(u.uRed, show.redFirst ? blue : red);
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

export const Globe = {
  init, resize, draw, project, unproject, bring, zoom, smallest, setHeightmap, setTheatre, setOwners, view, show, brush,
  setHover: v => { hover = v; }, size: () => [width, height], RAD, EARTH_KM, CAP, LAND_DEG,
};

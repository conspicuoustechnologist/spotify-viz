// Just enough OpenGL to run two full-window shaders. No libraries: opengl32.dll ships with Windows.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

static class GL {
    const string Dll = "opengl32.dll";
    [DllImport(Dll)] static extern IntPtr wglCreateContext(IntPtr dc);
    [DllImport(Dll)] static extern bool wglMakeCurrent(IntPtr dc, IntPtr rc);
    [DllImport(Dll)] static extern bool wglDeleteContext(IntPtr rc);
    [DllImport(Dll)] static extern IntPtr wglGetProcAddress(string name);
    [DllImport("gdi32.dll")] static extern int ChoosePixelFormat(IntPtr dc, byte[] pfd);
    [DllImport("gdi32.dll")] static extern bool SetPixelFormat(IntPtr dc, int format, byte[] pfd);
    [DllImport("gdi32.dll")] public static extern bool SwapBuffers(IntPtr dc);

    [DllImport(Dll)] public static extern void glGenTextures(int n, out int id);
    [DllImport(Dll)] public static extern void glBindTexture(int target, int id);
    [DllImport(Dll)] public static extern void glTexImage2D(int target, int level, int inner, int w, int h, int border, int format, int type, int[] data);
    [DllImport(Dll)] public static extern void glTexParameteri(int target, int name, int value);
    [DllImport(Dll)] public static extern void glViewport(int x, int y, int w, int h);
    [DllImport(Dll)] public static extern void glDrawArrays(int mode, int first, int count);
    [DllImport(Dll)] public static extern void glReadPixels(int x, int y, int w, int h, int format, int type, int[] data);
    [DllImport(Dll)] public static extern void glClear(int mask);
    [DllImport(Dll)] public static extern void glFinish();
    [DllImport(Dll)] public static extern int glGetError();

    public delegate int CreateShaderT(int type);
    public delegate void ShaderSourceT(int s, int n, string[] src, IntPtr len);
    public delegate void Int1T(int a);
    public delegate void Int2T(int a, int b);
    public delegate int CreateProgramT();
    public delegate void GetivT(int o, int name, out int value);
    public delegate void InfoLogT(int o, int max, out int len, StringBuilder log);
    public delegate int LocationT(int p, string name);
    public delegate void F1T(int l, float a);
    public delegate void F2T(int l, float a, float b);
    public delegate void F3T(int l, float a, float b, float c);
    public delegate void F4T(int l, float a, float b, float c, float d);
    public delegate void GenT(int n, out int id);
    public delegate void FbTexT(int target, int attach, int texTarget, int tex, int level);
    public delegate int StatusT(int target);
    public delegate void DrawBuffersT(int n, int[] bufs);
    public delegate int SwapIntervalT(int n);

    public static CreateShaderT CreateShader; public static ShaderSourceT ShaderSource;
    public static Int1T CompileShader, LinkProgram, UseProgram, ActiveTexture, GenerateMipmap;
    public static Int2T AttachShader, Uniform1i, BindFramebuffer;
    public static CreateProgramT CreateProgram; public static GetivT GetShaderiv, GetProgramiv;
    public static InfoLogT GetShaderInfoLog, GetProgramInfoLog; public static LocationT GetUniformLocation;
    public static F1T Uniform1f; public static F2T Uniform2f; public static F3T Uniform3f; public static F4T Uniform4f;
    public static GenT GenFramebuffers; public static FbTexT FramebufferTexture2D;
    public static StatusT CheckFramebufferStatus; public static DrawBuffersT DrawBuffers;

    static T Load<T>(string name) where T : class {
        IntPtr p = wglGetProcAddress(name);
        if (p == IntPtr.Zero) throw new Exception("This graphics driver is missing " + name + " (OpenGL 3.3 needed).");
        return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
    }

    public static IntPtr Start(IntPtr dc) {
        var pfd = new byte[40];
        pfd[0] = 40; pfd[2] = 1;
        BitConverter.GetBytes(0x8025).CopyTo(pfd, 4);  // window, OpenGL, double buffer, desktop composition
        pfd[9] = 32; pfd[16] = 8;                      // colour bits, alpha bits
        if (!SetPixelFormat(dc, ChoosePixelFormat(dc, pfd), pfd)) throw new Exception("Couldn't set up OpenGL.");
        IntPtr rc = wglCreateContext(dc);
        if (rc == IntPtr.Zero || !wglMakeCurrent(dc, rc)) throw new Exception("Couldn't start OpenGL.");
        CreateShader = Load<CreateShaderT>("glCreateShader"); ShaderSource = Load<ShaderSourceT>("glShaderSource");
        CompileShader = Load<Int1T>("glCompileShader"); LinkProgram = Load<Int1T>("glLinkProgram");
        UseProgram = Load<Int1T>("glUseProgram"); ActiveTexture = Load<Int1T>("glActiveTexture");
        GenerateMipmap = Load<Int1T>("glGenerateMipmap"); AttachShader = Load<Int2T>("glAttachShader");
        Uniform1i = Load<Int2T>("glUniform1i"); BindFramebuffer = Load<Int2T>("glBindFramebuffer");
        CreateProgram = Load<CreateProgramT>("glCreateProgram"); GetShaderiv = Load<GetivT>("glGetShaderiv");
        GetProgramiv = Load<GetivT>("glGetProgramiv"); GetShaderInfoLog = Load<InfoLogT>("glGetShaderInfoLog");
        GetProgramInfoLog = Load<InfoLogT>("glGetProgramInfoLog"); GetUniformLocation = Load<LocationT>("glGetUniformLocation");
        Uniform1f = Load<F1T>("glUniform1f"); Uniform2f = Load<F2T>("glUniform2f");
        Uniform3f = Load<F3T>("glUniform3f"); Uniform4f = Load<F4T>("glUniform4f");
        GenFramebuffers = Load<GenT>("glGenFramebuffers"); FramebufferTexture2D = Load<FbTexT>("glFramebufferTexture2D");
        CheckFramebufferStatus = Load<StatusT>("glCheckFramebufferStatus"); DrawBuffers = Load<DrawBuffersT>("glDrawBuffers");
        IntPtr swap = wglGetProcAddress("wglSwapIntervalEXT");
        if (swap != IntPtr.Zero) ((SwapIntervalT)Marshal.GetDelegateForFunctionPointer(swap, typeof(SwapIntervalT)))(1);
        return rc;
    }

    public static void Stop(IntPtr rc) { wglMakeCurrent(IntPtr.Zero, IntPtr.Zero); wglDeleteContext(rc); }
}

class Texture {
    public readonly int Id;
    public int W, H;
    readonly bool mips;
    public Texture(bool smooth, bool mips) {
        this.mips = mips;
        GL.glGenTextures(1, out Id);
        GL.glBindTexture(0x0DE1, Id);
        GL.glTexParameteri(0x0DE1, 0x2801, mips ? 0x2703 : smooth ? 0x2601 : 0x2600); // min filter
        GL.glTexParameteri(0x0DE1, 0x2800, smooth ? 0x2601 : 0x2600);                 // mag filter
        GL.glTexParameteri(0x0DE1, 0x2802, 0x812F);                                   // clamp to edge
        GL.glTexParameteri(0x0DE1, 0x2803, 0x812F);
    }
    // Pixels are ARGB ints, top row first. Null just allocates.
    public void Set(int w, int h, int[] argb) {
        W = w; H = h;
        GL.glBindTexture(0x0DE1, Id);
        GL.glTexImage2D(0x0DE1, 0, 0x8058, w, h, 0, 0x80E1, 0x1401, argb);
        if (!mips) return;
        // Intel's driver reads the texture as black unless every blur level is allocated up front.
        int level = 0;
        while (w > 1 || h > 1) {
            w = Math.Max(1, w / 2); h = Math.Max(1, h / 2);
            GL.glTexImage2D(0x0DE1, ++level, 0x8058, w, h, 0, 0x80E1, 0x1401, null);
        }
        GL.glTexParameteri(0x0DE1, 0x813D, level);   // highest level
    }
}

class Program {
    readonly int id;
    readonly Dictionary<string, int> where = new Dictionary<string, int>();
    const string Vertex = "#version 330\nvoid main(){ gl_Position = vec4(gl_VertexID==1?3.:-1., gl_VertexID==2?3.:-1., 0., 1.); }";

    public Program(string fragment) {
        id = GL.CreateProgram();
        foreach (var part in new[] { new { Type = 0x8B31, Src = Vertex }, new { Type = 0x8B30, Src = fragment } }) {
            int s = GL.CreateShader(part.Type), ok, n;
            GL.ShaderSource(s, 1, new[] { part.Src }, IntPtr.Zero);
            GL.CompileShader(s);
            GL.GetShaderiv(s, 0x8B81, out ok);
            var log = new StringBuilder(4096);
            if (ok == 0) { GL.GetShaderInfoLog(s, 4096, out n, log); throw new Exception("Shader: " + log); }
            GL.AttachShader(id, s);
        }
        int linked, m;
        GL.LinkProgram(id);
        GL.GetProgramiv(id, 0x8B82, out linked);
        var err = new StringBuilder(4096);
        if (linked == 0) { GL.GetProgramInfoLog(id, 4096, out m, err); throw new Exception("Shader link: " + err); }
    }
    int At(string name) {
        int l;
        if (!where.TryGetValue(name, out l)) where[name] = l = GL.GetUniformLocation(id, name);
        return l;
    }
    public void Use() { GL.UseProgram(id); }
    public void Set(string n, int v) { GL.Uniform1i(At(n), v); }
    public void Set(string n, double v) { GL.Uniform1f(At(n), (float)v); }
    public void Set(string n, double a, double b) { GL.Uniform2f(At(n), (float)a, (float)b); }
    public void Set(string n, double a, double b, double c, double d) { GL.Uniform4f(At(n), (float)a, (float)b, (float)c, (float)d); }
    public void Color(string n, int rgb) { GL.Uniform3f(At(n), (rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f); }
    public void Tex(string n, int unit, int texture) {
        GL.ActiveTexture(0x84C0 + unit);
        GL.glBindTexture(0x0DE1, texture);
        GL.ActiveTexture(0x84C0);
        Set(n, unit);
    }
}

static class Shaders {
    // Draws bars, rain, floor and title. Output 0 is the picture, output 1 is only the parts that glow.
    public const string Scene = @"#version 330
uniform sampler2D uCanvas, uText, uGlyph, uPrev, uLed, uCover, uLyric, uCredits, uFloorArt;
uniform vec4 uTile;                  // album art lying on the floor: left and near edge in grid squares, width and depth (0 = none)
uniform vec4 uCard;                  // music video credits: position and size in pixels
uniform float uCardShow;             // 0 to 1 as they fade in and out
uniform vec4 uWords;                 // lyrics: position and size in pixels, in their own strip below the title
uniform float uWordsShow;            // 0 to 1 as they fade in and out
uniform float uStrip;                // height of the title strip in pixels
uniform vec4 uArt;                   // album art: slot width, gap around the frame, frame size, outline thickness, in pixels
uniform float uTextY;                // where the title and timer start in their strip, in text pixels
uniform float uLedW;                 // width of the LED timer in text pixels, 0 when there is none
uniform vec2 uRes, uTextSize;
uniform vec4 uBars;                  // canvas position and size in pixels
uniform float uBlock, uHorizon, uVizH, uTextPx, uScroll, uTime, uRainT, uDecay, uRainPx, uSolid, uBack;   // uSolid, uBack: how opaque the bars and background are
uniform int uRain;
uniform vec3 uBg, uAccent, uAccent2;
layout(location=0) out vec4 scene;
layout(location=1) out vec4 emit;

float hash(vec2 p){ p = fract(p*vec2(123.34,456.21)); p += dot(p,p+45.32); return fract(p.x*p.y); }

vec4 canvas(vec2 q){
    vec2 c = floor((q-uBars.xy)/uBlock);
    if (any(lessThan(c,vec2(0))) || any(greaterThanEqual(c,uBars.zw/uBlock-.01))) return vec4(0);
    return texelFetch(uCanvas, ivec2(c), 0);
}
float letter(vec2 t){
    if (t.y<0. || t.y>=uTextSize.y || t.x<0. || t.x>=uTextSize.x) return 0.;
    return texelFetch(uText, ivec2(t), 0).a;
}
float led(vec2 t){                   // 1 = lit, about .25 = unlit segment
    if (t.y<0. || t.y>=13. || t.x<0. || t.x>=uLedW) return 0.;
    return texelFetch(uLed, ivec2(t), 0).a;
}
float lamp(vec2 t){ return step(.9, led(t)); }
void main(){
    vec2 p = vec2(gl_FragCoord.x, uRes.y-gl_FragCoord.y);
    vec3 col = uBg*uBack, e = vec3(0);   // colours are multiplied by their opacity throughout
    float a = uBack;
    if (p.y < uVizH) {
        float hz = uHorizon>0. ? uHorizon : uVizH;
        bool floorOn = uHorizon>0.;
        if (floorOn && p.y<hz) col += uBack*uAccent2*.30*exp(-(hz-p.y)/(uVizH*.16));
        if (uRain==1 && p.y<hz) {
            vec2 g = floor(p/uRainPx), cell = g/vec2(8,12); vec2 id = floor(cell);
            float rows = ceil(hz/uRainPx/12.), h = hash(vec2(id.x,7.)), len = 6.+h*14.;
            float head = mod(uRainT*(5.+9.*hash(vec2(id.x,3.)))+h*97., rows+len+4.);
            float d = floor(head)-id.y;
            if (d>=0. && d<len) {
                float n = floor(hash(id+floor(uTime*(1.+3.*hash(id)))*.37)*64.);
                vec2 at = vec2(mod(n,8.), floor(n/8.))*vec2(8,12) + mod(g,vec2(8,12));
                float k = texelFetch(uGlyph, ivec2(at), 0).a;
                float b = d<1. ? 1. : .62*(1.-d/len);
                vec3 c = mix(uAccent, vec3(1), d<1. ? .65 : 0.)*b*k;
                col += c; a = max(a, b*k); e += c*.55;
            }
        }
        if (floorOn && p.y>=hz) {
            float d = (p.y-hz+.5)/(uVizH-hz), z = 1./d;
            vec2 g = vec2((p.x-uRes.x*.5)/uRes.x*z*9., z*2.2+uTime*1.1);
            vec2 w = max(fwidth(vec2(g.x, z*2.2)), vec2(1e-4))*1.3;
            vec2 l = clamp(1.-abs(fract(g-.5)-.5)/w, 0., 1.);
            l *= clamp(.45/w, 0., 1.);
            float k = max(l.x,l.y)*smoothstep(0.,.25,d);
            col = mix((uBg+uAccent2*.10*(1.-d))*uBack, col, d);
            if (uTile.w>0.) {
                vec2 q = (g-uTile.xy)/uTile.zw, at = vec2(q.x, 1.-q.y);
                vec3 art = textureGrad(uFloorArt, at, dFdx(at), dFdy(at)).rgb;
                if (all(greaterThanEqual(q,vec2(0))) && all(lessThan(q,vec2(1)))) {
                    float t = smoothstep(.08,.3,d)*.9;
                    col = mix(col, art, t); a = max(a, t); e += art*t*.2;
                }
            }
            vec4 m = canvas(vec2(p.x, hz-(p.y-hz)*1.5));
            float shine = m.a*uSolid*.42*(1.-d)*(1.-d);
            vec3 mirror = m.rgb*shine;
            col += mirror; a = max(a, shine);
            col = mix(col, uAccent, k*.85); a = max(a,k*.85); e += uAccent*k*.6 + mirror*.5;
            float rim = exp(-abs(p.y-hz)/1.5);
            col += uAccent*rim; a = max(a,rim); e += uAccent*rim;
        }
        vec4 b = canvas(p);
        // Lit pixels are opaque; dots and unlit LEDs are half alpha and don't glow.
        if (b.a>.75) { col = mix(col, b.rgb, uSolid); a = mix(a, 1., uSolid); e = b.rgb*uSolid; }
        else if (b.a>.25) col = b.rgb*uBack;
        if (uDecay>0.) {
            vec3 old = max(texelFetch(uPrev, ivec2(gl_FragCoord.xy), 0).rgb*uDecay-.004, 0.);
            e = max(e, old);
            col = max(col, old); a = max(a, max(old.r,max(old.g,old.b)));
        }
        vec2 w = floor(p-uCard.xy);
        if (uCardShow>0. && all(greaterThanEqual(w,vec2(0))) && all(lessThan(w,uCard.zw))) {
            vec4 l = texelFetch(uCredits, ivec2(w), 0); l.a *= uCardShow;
            col = mix(col, l.rgb, l.a); a = mix(a, 1., l.a); e = mix(e, l.rgb*.15, l.a);
        }
    } else if (p.y >= uVizH+uStrip) {
        vec2 w = floor(p-uWords.xy);
        if (all(greaterThanEqual(w,vec2(0))) && all(lessThan(w,uWords.zw))) {
            vec4 l = texelFetch(uLyric, ivec2(w), 0); l.a *= uWordsShow;
            col = mix(col, l.rgb, l.a); a = mix(a, 1., l.a); e = l.rgb*l.a*.4;
        }
    } else {
        vec2 t = floor(vec2(p.x, p.y-uVizH)/uTextPx) - vec2(0,uTextY);
        float ledX = uRes.x - uLedW*uTextPx, room = ledX - uArt.x, over = uTextSize.x*uTextPx - room, k = 0., s = 0.;
        if (p.x>=room && p.x<ledX) {
            vec2 q = floor(vec2(p.x-room, p.y-uVizH)) - vec2(uArt.y,0), i = q-uArt.w;
            if (all(greaterThanEqual(q,vec2(0))) && all(lessThan(q,uArt.zz))) {
                if (all(greaterThanEqual(i,vec2(0))) && all(lessThan(i,uArt.zz-2.*uArt.w))) { col = texelFetch(uCover, ivec2(i), 0).rgb; a = 1.; }
                else k = 1.;
            }
        } else if (p.x>=ledX) {
            t.x = floor((p.x-ledX)/uTextPx);
            k = lamp(t);
            s = max(max(lamp(t+vec2(1,0)),lamp(t-vec2(1,0))), max(lamp(t+vec2(0,1)),lamp(t-vec2(0,1))));
            col = mix(col, uAccent*uBack, led(t)*(1.-k)*.6);
        } else {
        t.x += over>0. ? uScroll : floor(over/uTextPx*.5);
        if (over>0.) t.x = mod(t.x, uTextSize.x);
        k = letter(t);
        s = max(max(letter(t+vec2(1,0)),letter(t-vec2(1,0))), max(letter(t+vec2(0,1)),letter(t-vec2(0,1))));
        }
        s *= .75*(1.-uBack);             // dark outline, only needed over the desktop
        col *= 1.-s; a = mix(a, 1., s);
        col = mix(col, uAccent, k); a = max(a,k); e = uAccent*k*.7;
    }
    scene = vec4(min(col,1.), a);
    emit = vec4(min(e,1.), 1);
}";

    // Adds glow, the CRT tube effect, and the window's edge.
    public const string Finish = @"#version 330
uniform sampler2D uScene, uEmit, uButtons, uBadge;
uniform vec4 uPlate, uKey, uSwitch;  // the nameplate, the playlist button and the Expert / Novice switch on the TV: position and size in pixels
uniform float uChin;                 // extra height below the TV's screen
uniform vec4 uBtn;                   // window buttons: position and size in pixels
uniform float uBtnPx, uBtnShow;
uniform vec2 uRes, uOuter;           // picture size, and whole window including the bezel
uniform float uGlow, uTime, uLine, uBezel, uRound, uEdge, uBack;
uniform float uDegauss, uStatic, uSeed;   // seconds into a degauss (negative = none), strength of the static, and a number that changes every frame
uniform float uPanel, uDial;         // width of the TV set's control panel on the right (0 = plain monitor), and how far the channel dial is turned
uniform int uCrt, uSee;
out vec4 color;
float hash(vec2 p){ p = fract(p*vec2(123.34,456.21)); p += dot(p,p+45.32); return fract(p.x*p.y); }
vec3 soft(vec2 uv, float lod){
    vec2 o = .5*exp2(lod)/uRes;
    return .25*(textureLod(uEmit,uv+o,lod).rgb+textureLod(uEmit,uv-o,lod).rgb
        +textureLod(uEmit,uv+vec2(o.x,-o.y),lod).rgb+textureLod(uEmit,uv+vec2(-o.x,o.y),lod).rgb);
}
// Distance to a rounded box centred on 0: negative inside.
float box(vec2 p, vec2 size, float r){
    vec2 q = abs(p)-size*.5+r;
    return length(max(q,0.))+min(max(q.x,q.y),0.)-r;
}
// How much a surface facing away from the box centre catches light from the top left, -1 to 1.
float lit(vec2 p, vec2 size, float r){
    vec2 n = vec2(box(p+vec2(.5,0),size,r)-box(p-vec2(.5,0),size,r), box(p+vec2(0,.5),size,r)-box(p-vec2(0,.5),size,r));
    return dot(normalize(n+1e-5), normalize(vec2(-1,2)));
}
// A TV dial centred on 0 with radius r, over whatever is behind it. y points down.
vec3 dial(vec3 under, vec2 p, float r, float turn){
    float d = length(p), ang = atan(p.x,-p.y);
    float tick = abs(fract(ang/6.2832*12.+.5)-.5)*6.2832/12.*d;              // the numbers' marks around it
    under = mix(under, vec3(.75,.73,.66), clamp(max(r*.05,.6)-tick+.5,0.,1.)*step(r*1.14,d)*step(d,r*1.34));
    under *= 1.-.6*(1.-smoothstep(r*.9,r*1.2,length(p-vec2(r*.08,r*.12))));  // shadow
    float ridge = .5+.5*sin(ang*36.);
    vec3 rim = vec3(.30,.30,.32)*(.6+.35*ridge)*(1.+.7*dot(p/max(d,.01),vec2(-.6,-.8)));
    vec3 face = vec3(.62,.62,.64)*(1.+.22*cos(2.*ang+.8))*(1.+.15*dot(p/r,vec2(-.6,-.8)));   // brushed metal
    vec2 h = mat2(cos(turn),-sin(turn),sin(turn),cos(turn))*p;               // the grip across the middle
    float grip = box(h, vec2(r*.34,r*1.5), r*.12);
    face = mix(face, vec3(.16,.16,.18)*(1.+.8*smoothstep(r*.02,-r*.12,abs(h.x)-r*.1)), clamp(.5-grip,0.,1.));
    face = mix(face, vec3(.95,.93,.85), clamp(.5-box(h+vec2(0,r*.52), vec2(max(r*.08,1.2),r*.34), 0.),0.,1.));   // pointer
    vec3 c = mix(face, rim, smoothstep(r*.8-.5,r*.8+.5,d));
    return mix(under, c, clamp(r-d+.5,0.,1.));
}
void main(){
    vec2 f = gl_FragCoord.xy-vec2(uBezel,uBezel+uChin), uv = f/uRes, mid = gl_FragCoord.xy-uOuter*.5;
    float glass = -1.;               // distance outside the CRT's glass
    if (uCrt==1) {
        vec2 c = uv*2.-1.;
        c *= 1.+c.yx*c.yx*(uBezel>0. ? vec2(.012,.035) : vec2(.025,.045));
        uv = c*.5+.5;
        glass = box((uv-.5)*uRes, uRes, uBezel*.9);
    }
    vec2 at = uv, split = vec2(0);       // where to look in the picture, and how far red and blue drift apart
    float shake = uDegauss>=0. ? exp(-uDegauss*1.9)*smoothstep(0.,.05,uDegauss) : 0.;
    if (shake>0.) {
        at += shake*vec2(.030*sin(uv.y*17.+uDegauss*46.)+.012*sin(uv.y*41.-uDegauss*71.), .022*sin(uv.x*13.+uDegauss*52.));
        split = shake*.022*vec2(sin(uDegauss*38.+uv.y*6.), cos(uDegauss*31.+uv.x*5.));
    }
    float band = 0.;
    if (uStatic>0.) {                    // rows of the picture tear sideways
        float row = floor(uv.y*uRes.y/uLine/3.);
        band = smoothstep(.55,1.,hash(vec2(floor(row/7.),uSeed)));
        at.x += uStatic*(.012*(hash(vec2(row,uSeed))-.5)+.05*band*(hash(vec2(floor(row/7.),uSeed+3.))-.5));
    }
    vec4 s = uCrt==1 ? texture(uScene,at) : texelFetch(uScene, ivec2(f), 0);
    if (shake>0.) { s.r = texture(uScene,at+split).r; s.b = texture(uScene,at-split).b; }
    vec3 col = s.rgb; float a = s.a;
    if (uGlow>0.) {
        vec3 g = (soft(at,2.)*.22+soft(at,3.)*.24+soft(at,4.)*.24+soft(at,5.)*.2+soft(at,6.)*.16)*uGlow;
        g += (hash(gl_FragCoord.xy)-.5)/255.;
        g = clamp(g,0.,1.)*mix(1., .3, max(s.r,max(s.g,s.b)));   // keep the bars' own colours
        col = 1.-(1.-col)*(1.-g);
        a = max(a, max(g.r,max(g.g,g.b)));
    }
    if (uSee==0) a = 1.;
    if (shake>0.) {                      // magnetised blotches of colour that swirl and die away
        float swirl = length(uv-vec2(.5+.25*sin(uDegauss*7.),.5+.2*cos(uDegauss*9.)))*2.2+.25*sin(uv.x*7.+uDegauss*11.)-uDegauss*2.;
        vec3 tint = .5+.5*cos(6.2832*(swirl+vec3(0,.33,.67)));
        float k = min(1., shake*1.3);
        col = mix(col, col*tint*1.6, k)+tint*.20*k; a = max(a, .5*k);
    }
    if (uStatic>0.) {
        vec2 grain = floor(vec2(uv.x*uRes.x/uLine*.7, uv.y*uRes.y/uLine));
        float speck = hash(grain+vec2(uSeed*13.7,uSeed*7.3));
        float reach = mix(14., 110., hash(vec2(grain.y+.5,uSeed*3.1)));     // each row has streaks of its own length
        float streak = hash(vec2(floor(grain.x/reach+hash(vec2(grain.y,uSeed*5.7))*9.), grain.y+uSeed*11.3));
        float n = mix(streak, speck, .15), k = uStatic*(.38+.5*band);
        col = mix(col, vec3(n*n*.9), k); a = mix(a, 1., k);
    }
    if (uCrt==1) {
        float y = (1.-uv.y)*uRes.y/uLine;
        float scan = .62+.38*sin(6.2832*(y-.25));
        float lum = max(col.r,max(col.g,col.b));
        col *= mix(scan, 1., lum*.35)*1.22;
        vec2 v = clamp(uv*(1.-uv), 0., 1.);
        col *= mix(.55, 1., clamp(pow(v.x*v.y*16., .28), 0., 1.));
        col *= 1.+.018*sin(uTime*47.)+.012*sin(uTime*13.);
        col = min(col, vec3(a));
      if (uBezel>0.) {
        // The monitor's plastic: raised at the outside, sloping down to the glass.
        float outside = -box(mid, uOuter, uRound), lip = uBezel*.38;
        vec3 plastic = vec3(.125,.13,.145)*(1.+.25*gl_FragCoord.y/uOuter.y) + (hash(gl_FragCoord.xy)-.5)*.012;
        vec2 tl = vec2(gl_FragCoord.x, uOuter.y-gl_FragCoord.y);         // from the top left corner
        if (uPanel>0.) {                 // glossy cream plastic, like a 70s portable
            float h = tl.y/uOuter.y, rim = -box(mid, uOuter, uRound)/uBezel;
            plastic = mix(vec3(.93,.87,.70), vec3(.74,.65,.46), h) + (hash(gl_FragCoord.xy)-.5)*.01;
            plastic += vec3(1.,.85,.65)*.28*exp(-pow((rim-.32)/.10,2.))*smoothstep(.35,0.,h);   // shine along the top
        }
        plastic += .16*lit(mid,uOuter,uRound)*(1.-smoothstep(0.,uBezel*.22,outside));
        float slope = 1.-smoothstep(lip*.8,lip,glass);
        plastic = mix(plastic, vec3(.055,.057,.065)*(1.-.75*lit((uv-.5)*uRes,uRes,uBezel*.9)), slope);
        // Light from the picture spilling onto the slope.
        vec2 near = clamp(uv, 4./uRes, 1.-4./uRes);
        vec3 spill = soft(near,3.)*.5+soft(near,5.)*.7;
        plastic += spill*(slope*.55+.12)*exp(-max(glass,0.)/uBezel*1.6);
        plastic *= 1.-.7*exp(-max(glass,0.)/1.2);
        if (uPanel>0.) {
            vec2 size = vec2(uPanel-uBezel*.35, uOuter.y-uBezel*1.7), at = tl-vec2(uOuter.x-uBezel*.85-size.x*.5, uOuter.y*.5);
            float d = box(at, size, uBezel*.3), r = min(size.x*.31, size.y*.125), high = r*1.54-size.y*.5;
            vec3 plate = vec3(.075,.075,.085)*(1.15-.3*at.y/size.y);
            plate = dial(plate, at-vec2(0,high), r, uDial);
            plate = dial(plate, at-vec2(0,high+r*3.05), r, -.7);
            float gap = max(3., size.y*.03), top = high+r*4.9, bottom = size.y*.5-max(size.x*.26,11.);   // speaker slots
            if (at.y>top && at.y<bottom && abs(at.x)<size.x*.36) plate = mix(vec3(.015), vec3(.16,.16,.175), smoothstep(.45,.6,fract((at.y-top)/gap)));
            float bulb = clamp(size.x*.045, 1.8, 6.);                    // power light
            vec2 led = at-vec2(0, size.y*.5-max(size.x*.13,5.5));
            plate = mix(plate, vec3(.02), clamp(bulb*1.5-length(led)+.5,0.,1.));
            plate = mix(plate, vec3(1.,.10,.06)+.75*exp(-dot(led+bulb*.3,led+bulb*.3)/(bulb*bulb*.18)), clamp(bulb-length(led)+.5,0.,1.));
            plate += vec3(.55,.03,.02)*exp(-max(length(led)-bulb,0.)/(bulb*1.4))*step(bulb,length(led));
            plate += .10*step(-max(1.,uBezel*.07),d)*sign(-at.x*size.y-at.y*size.x);                   // edge catching the light
            plastic = mix(plastic*(1.-.5*exp(-max(d,0.)/2.)), max(plate,0.), clamp(.5-d,0.,1.));
            for (int i = 0; i < 3; i++) {
                vec4 q = i==0 ? uPlate : i==1 ? uKey : uSwitch;
                if (q.z<1.) continue;
                vec2 n = floor(tl-q.xy);
                plastic *= 1.-.45*exp(-max(box(tl-q.xy-q.zw*.5-vec2(1,1.5), q.zw, 2.),0.)/1.5);   // its shadow
                if (all(greaterThanEqual(n,vec2(0))) && all(lessThan(n,q.zw))) { vec4 t = texelFetch(uBadge, ivec2(n)+ivec2(0,i*int(uPlate.w)), 0); plastic = mix(plastic, t.rgb, t.a); }
            }
        }
        float k = clamp(glass+.5, 0., 1.);
        col = mix(col, plastic, k); a = mix(a, 1., k);
      } else {                         // full screen: no surround, just the curved picture
        float k = clamp(.5-glass, 0., 1.);
        col *= k; a = max(a*k, uBack);
      }
    } else if (uEdge>0.) {
        float outside = -box(mid, uOuter, uRound);
        float k = 1.-smoothstep(uEdge-.5, uEdge+.5, outside);
        col = mix(col, vec3(.2,.205,.23)+.17*lit(mid,uOuter,uRound), k*uBack);
        a = mix(a, 1., k*uBack);
    }
    vec2 q = vec2(gl_FragCoord.x, uOuter.y-gl_FragCoord.y)-uBtn.xy;
    if (uBtnShow>0. && all(greaterThanEqual(q,vec2(0))) && all(lessThan(q,uBtn.zw))) {
        vec4 t = texelFetch(uButtons, ivec2(q/uBtnPx), 0);
        col = mix(col, t.rgb, t.a*uBtnShow); a = mix(a, 1., t.a*uBtnShow);
    }
    float shape = uRound>0. ? clamp(.5-box(mid, uOuter, uRound), 0., 1.) : 1.;
    color = vec4(min(col,vec3(a)), a)*shape;
}";
}

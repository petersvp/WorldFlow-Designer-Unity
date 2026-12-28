using System;
using UnityEngine;
using UnityEngine.Rendering;
using PiDev.WorldFlow.Noise;

namespace PiDev.WorldFlow.Noise.Graph
{
    public class NFLGraphNodeResult : ScriptableObject
    {
        private const int Vector4Stride = sizeof(float) * 4;
        internal const int MaxRegisterBufferBytes = 64 * 1024 * 1024;

        [SerializeField, HideInInspector] private NFLGraph graph;
        [SerializeField, HideInInspector] private string nodeId;
        [NonSerialized] private NFLGraph compiledGraph;
        [NonSerialized] private int compiledProgramIndex = -1;
        [NonSerialized] private bool hasInstructions;
        [NonSerialized] private NFLGraphRegisterGpuProgram program;
        [NonSerialized] private ComputeShader textureShader;

        public NFLGraph Graph => graph;
        public string NodeId => nodeId;

        public int Revision { get; private set; }

        internal NFLGraphRegisterGpuProgram CachedProgram => program;
        internal void ReleaseIfCurrent(NFLGraphRegisterGpuProgram owned)
        {
            if (program==owned) ReleaseProgram();
        }

        public void InvalidateProgram()
        {
            ++Revision;
            ReleaseProgram();
        }

        /// <summary>Bind the cached interpreter for a custom sampling kernel. Dispatch at most the
        /// returned number of invocations per batch, restarting register indices at zero each time.
        /// The result asset retains ownership of all bound buffers.</summary>
        internal int BindSamples(ComputeShader shader, int kernel, int count, out int programIndex)
        {
            if (graph == null || string.IsNullOrEmpty(nodeId) || !EnsureProgram() || !hasInstructions)
                throw new InvalidOperationException($"Missing or invalid NoiseFlow output on {name}.");
            programIndex = compiledProgramIndex;
            int batch = Mathf.Min(count, Mathf.Max(1, MaxRegisterBufferBytes / Vector4Stride / program.RegisterCount));
            program.Bind(shader, kernel, batch);
            return batch;
        }

        public void SetSource(NFLGraph sourceGraph, string sourceNodeId)
        {
            if (graph == sourceGraph && string.Equals(nodeId, sourceNodeId, StringComparison.Ordinal)) return;
            InvalidateProgram();
            graph = sourceGraph;
            nodeId = sourceNodeId;
        }

        public bool Render2D(RenderTexture target, Vector3 origin, Vector2 scale,
            float rotationDegrees = 0f)
        {
            if (!TryPrepareTarget(target, TextureDimension.Tex2D, out int kernel)) return false;
            return DispatchTexture(target, kernel, origin, new Vector3(scale.x, scale.y, 1f),
                new Vector3(0f, 0f, rotationDegrees), 2);
        }

        public bool Render3D(RenderTexture target, Vector3 origin, Vector3 scale,
            Vector3 rotationDegrees,bool transient=false)
        {
            var previous=program;
            try
            {
                if (!TryPrepareTarget(target, TextureDimension.Tex3D, out int kernel)) return false;
                return DispatchTexture(target, kernel, origin, scale, rotationDegrees, 3);
            }
            finally
            {
                if (transient && program!=previous) ReleaseProgram();
            }
        }

        public static RenderTexture Create2DTarget(int width, int height)
        {
            var target = new RenderTexture(width, height, 0, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear)
            {
                dimension = TextureDimension.Tex2D,
                enableRandomWrite = true,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            target.Create();
            return target;
        }

        public static RenderTexture Create3DTarget(int width, int height, int depth)
        {
            var target = new RenderTexture(width, height, 0, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear)
            {
                dimension = TextureDimension.Tex3D,
                volumeDepth = depth,
                enableRandomWrite = true,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            target.Create();
            return target;
        }

        public Color GetPixel(Texture2D texture, int x, int y)
        {
            if (texture == null) throw new ArgumentNullException(nameof(texture));
            return texture.GetPixel(x, y);
        }

        public Color GetInterpolatedPixel(Texture2D texture, Vector2 uv)
        {
            if (texture == null) throw new ArgumentNullException(nameof(texture));
            return texture.GetPixelBilinear(uv.x, uv.y);
        }

        public Color GetPixel(Texture3D texture, int x, int y, int z)
        {
            if (texture == null) throw new ArgumentNullException(nameof(texture));
            return texture.GetPixel(x, y, z);
        }

        public Color GetInterpolatedPixel(Texture3D texture, Vector3 uvw)
        {
            if (texture == null) throw new ArgumentNullException(nameof(texture));
            return texture.GetPixelBilinear(uvw.x, uvw.y, uvw.z);
        }

        public void RequestPixel(RenderTexture texture, Vector2 uv, Action<Color> completed)
        {
            ValidateReadbackTexture(texture, TextureDimension.Tex2D, completed);
            int x = Mathf.Clamp(Mathf.FloorToInt(uv.x * texture.width), 0, texture.width - 1);
            int y = Mathf.Clamp(Mathf.FloorToInt(uv.y * texture.height), 0, texture.height - 1);
            AsyncGPUReadback.Request(texture, 0, x, 1, y, 1, 0, 1,
                request => completed(request.hasError ? Color.clear : request.GetData<Color>()[0]));
        }

        public void RequestInterpolatedPixel(RenderTexture texture, Vector2 uv,
            Action<Color> completed)
        {
            ValidateReadbackTexture(texture, TextureDimension.Tex2D, completed);
            float x = Mathf.Clamp01(uv.x) * texture.width - 0.5f;
            float y = Mathf.Clamp01(uv.y) * texture.height - 0.5f;
            int rawX0 = Mathf.FloorToInt(x);
            int rawY0 = Mathf.FloorToInt(y);
            int x0 = Mathf.Clamp(rawX0, 0, texture.width - 1);
            int y0 = Mathf.Clamp(rawY0, 0, texture.height - 1);
            int x1 = Mathf.Clamp(rawX0 + 1, 0, texture.width - 1);
            int y1 = Mathf.Clamp(rawY0 + 1, 0, texture.height - 1);
            float tx = Mathf.Clamp01(x - rawX0);
            float ty = Mathf.Clamp01(y - rawY0);
            int left = Mathf.Min(x0, x1);
            int bottom = Mathf.Min(y0, y1);
            int width = Mathf.Max(x0, x1) - left + 1;
            int height = Mathf.Max(y0, y1) - bottom + 1;
            AsyncGPUReadback.Request(texture, 0, left, width, bottom, height, 0, 1, request =>
            {
                if (request.hasError)
                {
                    completed(Color.clear);
                    return;
                }
                var pixels = request.GetData<Color>();
                Color c00 = pixels[(y0 - bottom) * width + x0 - left];
                Color c10 = pixels[(y0 - bottom) * width + x1 - left];
                Color c01 = pixels[(y1 - bottom) * width + x0 - left];
                Color c11 = pixels[(y1 - bottom) * width + x1 - left];
                completed(Color.Lerp(Color.Lerp(c00, c10, tx), Color.Lerp(c01, c11, tx), ty));
            });
        }

        public void RequestPixel(RenderTexture texture, Vector3 uvw, Action<Color> completed)
        {
            ValidateReadbackTexture(texture, TextureDimension.Tex3D, completed);
            int x = Mathf.Clamp(Mathf.FloorToInt(uvw.x * texture.width), 0, texture.width - 1);
            int y = Mathf.Clamp(Mathf.FloorToInt(uvw.y * texture.height), 0, texture.height - 1);
            int z = Mathf.Clamp(Mathf.FloorToInt(uvw.z * texture.volumeDepth), 0, texture.volumeDepth - 1);
            AsyncGPUReadback.Request(texture, 0, x, 1, y, 1, z, 1,
                request => completed(request.hasError ? Color.clear : request.GetData<Color>()[0]));
        }

        public void RequestInterpolatedPixel(RenderTexture texture, Vector3 uvw,
            Action<Color> completed)
        {
            ValidateReadbackTexture(texture, TextureDimension.Tex3D, completed);
            float x = Mathf.Clamp01(uvw.x) * texture.width - 0.5f;
            float y = Mathf.Clamp01(uvw.y) * texture.height - 0.5f;
            float z = Mathf.Clamp01(uvw.z) * texture.volumeDepth - 0.5f;
            int rawX0 = Mathf.FloorToInt(x);
            int rawY0 = Mathf.FloorToInt(y);
            int rawZ0 = Mathf.FloorToInt(z);
            int x0 = Mathf.Clamp(rawX0, 0, texture.width - 1);
            int y0 = Mathf.Clamp(rawY0, 0, texture.height - 1);
            int z0 = Mathf.Clamp(rawZ0, 0, texture.volumeDepth - 1);
            int x1 = Mathf.Clamp(rawX0 + 1, 0, texture.width - 1);
            int y1 = Mathf.Clamp(rawY0 + 1, 0, texture.height - 1);
            int z1 = Mathf.Clamp(rawZ0 + 1, 0, texture.volumeDepth - 1);
            float tx = Mathf.Clamp01(x - rawX0);
            float ty = Mathf.Clamp01(y - rawY0);
            float tz = Mathf.Clamp01(z - rawZ0);
            int left = Mathf.Min(x0, x1);
            int bottom = Mathf.Min(y0, y1);
            int back = Mathf.Min(z0, z1);
            int width = Mathf.Max(x0, x1) - left + 1;
            int height = Mathf.Max(y0, y1) - bottom + 1;
            int depth = Mathf.Max(z0, z1) - back + 1;
            AsyncGPUReadback.Request(texture, 0, left, width, bottom, height, back, depth, request =>
            {
                if (request.hasError)
                {
                    completed(Color.clear);
                    return;
                }
                var pixels = request.GetData<Color>();
                int x0Local = x0 - left;
                int x1Local = x1 - left;
                int y0Local = y0 - bottom;
                int y1Local = y1 - bottom;
                int z0Local = z0 - back;
                int z1Local = z1 - back;
                Color c000 = pixels[x0Local + width * (y0Local + height * z0Local)];
                Color c100 = pixels[x1Local + width * (y0Local + height * z0Local)];
                Color c010 = pixels[x0Local + width * (y1Local + height * z0Local)];
                Color c110 = pixels[x1Local + width * (y1Local + height * z0Local)];
                Color c001 = pixels[x0Local + width * (y0Local + height * z1Local)];
                Color c101 = pixels[x1Local + width * (y0Local + height * z1Local)];
                Color c011 = pixels[x0Local + width * (y1Local + height * z1Local)];
                Color c111 = pixels[x1Local + width * (y1Local + height * z1Local)];
                Color low = Color.Lerp(Color.Lerp(c000, c100, tx), Color.Lerp(c010, c110, tx), ty);
                Color high = Color.Lerp(Color.Lerp(c001, c101, tx), Color.Lerp(c011, c111, tx), ty);
                completed(Color.Lerp(low, high, tz));
            });
        }

        private bool TryPrepareTarget(RenderTexture target, TextureDimension dimension, out int kernel)
        {
            kernel = -1;
            if (target == null || graph == null || string.IsNullOrEmpty(nodeId)) return false;
            if (target.dimension != dimension || !target.enableRandomWrite ||
                target.format != RenderTextureFormat.ARGBFloat)
                throw new ArgumentException("NoiseFlow results require an ARGBFloat random-write " +
                    "RenderTexture with the matching 2D or 3D dimension.", nameof(target));
            if (!target.IsCreated() && !target.Create()) return false;
            if (!EnsureProgram()) return false;
            if (textureShader == null)
                textureShader = Resources.Load<ComputeShader>("wfNoiseFlow/NoiseFlowRegisterTexture");
            if (textureShader == null) return false;
            kernel = textureShader.FindKernel(dimension == TextureDimension.Tex2D ? "Render2D" : "Render3D");
            return true;
        }

        private bool EnsureProgram()
        {
            int nodeIndex = graph.FindNodeIndex(nodeId);
            if (nodeIndex < 0) return false;
            if (program != null && compiledGraph == graph && compiledProgramIndex == nodeIndex) return true;
            ReleaseProgram();
            NFLGraphRegisterBytecode bytecode = NFLGraphRegisterCompiler.Compile(graph);
            if (nodeIndex >= bytecode.ProgramCount) return false;
            program = new NFLGraphRegisterGpuProgram(bytecode);
            hasInstructions = bytecode.Programs[nodeIndex].y > 0;
            compiledGraph = graph;
            compiledProgramIndex = nodeIndex;
            return true;
        }

        private bool DispatchTexture(RenderTexture target, int kernel, Vector3 origin,
            Vector3 scale, Vector3 rotationDegrees, int dimension)
        {
            int width = target.width;
            int height = target.height;
            int depth = dimension == 3 ? target.volumeDepth : 1;
            long totalLong = (long)width * height * depth;
            if (totalLong > int.MaxValue)
                throw new ArgumentException("The target texture contains more elements than the " +
                    "NoiseFlow texture renderer can index.", nameof(target));
            int total = (int)totalLong;
            int batchSize = Mathf.Max(1, MaxRegisterBufferBytes / (Vector4Stride * program.RegisterCount));
            textureShader.SetInt("_ProgramIndex", compiledProgramIndex);
            textureShader.SetInt("_CoordinateDimension", dimension);
            textureShader.SetInt("_TargetWidth", width);
            textureShader.SetInt("_TargetHeight", height);
            textureShader.SetInt("_TargetDepth", depth);
            textureShader.SetVector("_RenderOrigin",
                new Vector4(origin.x, origin.y, origin.z, 0f));
            textureShader.SetVector("_RenderScale",
                new Vector4(scale.x, scale.y, scale.z, 0f));
            textureShader.SetVector("_RenderRotationDegrees",
                new Vector4(rotationDegrees.x, rotationDegrees.y, rotationDegrees.z, 0f));
            textureShader.SetTexture(kernel,
                dimension == 2 ? "_Target2D" : "_Target3D", target);

            for (int firstElement = 0; firstElement < total; firstElement += batchSize)
            {
                int count = Mathf.Min(batchSize, total - firstElement);
                program.Bind(textureShader, kernel, count);
                textureShader.SetInt("_ElementStart", firstElement);
                textureShader.SetInt("_ElementCount", count);
                textureShader.Dispatch(kernel, (count + 63) / 64, 1, 1);
            }
            return true;
        }

        private static void ValidateReadbackTexture(RenderTexture texture, TextureDimension dimension,
            Action<Color> completed)
        {
            if (texture == null) throw new ArgumentNullException(nameof(texture));
            if (completed == null) throw new ArgumentNullException(nameof(completed));
            if (texture.dimension != dimension || texture.format != RenderTextureFormat.ARGBFloat)
                throw new ArgumentException("Pixel requests require a matching ARGBFloat RenderTexture.",
                    nameof(texture));
        }

        private void OnDisable() => ReleaseProgram();

        private void ReleaseProgram()
        {
            program?.Dispose();
            program = null;
            compiledGraph = null;
            compiledProgramIndex = -1;
        }
    }
}

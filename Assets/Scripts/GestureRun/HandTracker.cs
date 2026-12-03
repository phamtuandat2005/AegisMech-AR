using System;
using System.Globalization;
using Unity.InferenceEngine;
using Unity.Mathematics;
using UnityEngine;

namespace MechChess.GestureRun
{
    /// <summary>
    /// Webcam hand tracking with Google's BlazeHand models running on Unity Inference Engine.
    /// Pipeline adapted from Unity's official sample (Apache-2.0):
    /// github.com/Unity-Technologies/inference-engine-samples/tree/main/BlazeDetectionSample/Hand
    /// Landmarks are published in mirrored, normalised view space (0..1, y up) so they match
    /// what the player sees in a selfie preview.
    /// </summary>
    public class HandTracker : MonoBehaviour
    {
        public enum State { Starting, Running, NoCamera, Unsupported, Failed }

        public const int NumKeypoints = 21;
        const int NumAnchors = 2016;
        const int DetectorSize = 192;
        const int LandmarkerSize = 224;
        const float DetectorThreshold = 0.5f;
        const float PresenceThreshold = 0.5f;

        public State Status { get; private set; } = State.Starting;
        public string StatusDetail { get; private set; } = "";
        public WebCamTexture Camera { get; private set; }
        public bool HandVisible { get; private set; }
        /// Increments every time a new inference result has been published.
        public int ResultId { get; private set; }
        public readonly Vector2[] Landmarks = new Vector2[NumKeypoints];

        float[,] _anchors;
        Worker _detector, _landmarker;
        Tensor<float> _detectorInput, _landmarkerInput;
        ComputeShader _sampler;
        int _kernel;
        System.Threading.CancellationToken _ct;

        async void Start()
        {
            // Unity requires the token to be read before the object is destroyed; cache it for the async loop.
            _ct = destroyCancellationToken;
            if (!SystemInfo.supportsComputeShaders)
            {
                // shortcut: GPU compute only; CPU sampling path not implemented, add one if low-end PCs need tracking.
                Fail(State.Unsupported, "GPU không hỗ trợ compute shader");
                return;
            }

            try { LoadModels(); }
            catch (Exception e) { Fail(State.Failed, "Không tải được mô hình: " + e.Message); return; }

            if (WebCamTexture.devices.Length == 0) { Fail(State.NoCamera, "Không tìm thấy webcam"); return; }

            var devices = WebCamTexture.devices;
            string name = devices[0].name;
            foreach (var d in devices) if (d.isFrontFacing) { name = d.name; break; }
            Camera = new WebCamTexture(name, 640, 480, 30);
            Camera.Play();

            // Wait for the first real frame (webcams report 16x16 until they start streaming).
            float t0 = Time.realtimeSinceStartup;
            while (Camera != null && Camera.width <= 16)
            {
                if (_ct.IsCancellationRequested) return;
                if (Time.realtimeSinceStartup - t0 > 8f) { Fail(State.NoCamera, "Webcam không phản hồi (đang bị ứng dụng khác dùng?)"); return; }
                await Awaitable.NextFrameAsync();
            }
            if (Camera == null) return;

            Status = State.Running;
            while (!_ct.IsCancellationRequested)
            {
                try { await Detect(Camera); }
                catch (OperationCanceledException) { break; }
                catch (Exception e)
                {
                    if (_ct.IsCancellationRequested) break;
                    Fail(State.Failed, "Lỗi nhận diện: " + e.Message);
                    Debug.LogException(e);
                    break;
                }
                await Awaitable.NextFrameAsync();
            }
        }

        void Fail(State s, string detail)
        {
            Status = s;
            StatusDetail = detail;
            HandVisible = false;
            Debug.LogWarning("[HandTracker] " + detail);
        }

        void LoadModels()
        {
            var detAsset = Resources.Load<ModelAsset>("HandTracking/hand_detector");
            var lmAsset = Resources.Load<ModelAsset>("HandTracking/hand_landmarks_detector");
            var csv = Resources.Load<TextAsset>("HandTracking/anchors");
            _sampler = Resources.Load<ComputeShader>("HandTracking/HandImageSample");
            if (detAsset == null || lmAsset == null || csv == null || _sampler == null)
                throw new Exception("thiếu file trong Resources/HandTracking");
            _kernel = _sampler.FindKernel("ImageSample");
            _anchors = LoadAnchors(csv.text);

            // Reduce the 2016 candidate palms to the single best one on the GPU.
            var detModel = ModelLoader.Load(detAsset);
            var graph = new FunctionalGraph();
            var input = graph.AddInput(detModel, 0);
            var outputs = Functional.Forward(detModel, input);
            var boxes = outputs[0];   // (1, 2016, 18)
            var scores = outputs[1];  // (1, 2016, 1)
            var best = Functional.ArgMax(scores, 1).Squeeze();
            var bestBox = Functional.IndexSelect(boxes, 1, best).Unsqueeze(0);
            var bestScore = Functional.IndexSelect(Functional.Sigmoid(Functional.Clamp(scores, -100f, 100f)), 1, best).Unsqueeze(0);
            _detector = new Worker(graph.Compile(best, bestScore, bestBox), BackendType.GPUCompute);
            _landmarker = new Worker(ModelLoader.Load(lmAsset), BackendType.GPUCompute);

            _detectorInput = new Tensor<float>(new TensorShape(1, DetectorSize, DetectorSize, 3));
            _landmarkerInput = new Tensor<float>(new TensorShape(1, LandmarkerSize, LandmarkerSize, 3));
        }

        async Awaitable Detect(Texture tex)
        {
            int w = tex.width, h = tex.height;
            int size = Mathf.Max(w, h);

            // tensor (top-left origin) -> image pixels (bottom-left origin), letterboxed square
            float scale = size / (float)DetectorSize;
            var M = Mul(Translation(0.5f * (new float2(w, h) + new float2(-size, size))), Scale(new float2(scale, -scale)));
            Sample(tex, _detectorInput, M);
            _detector.Schedule(_detectorInput);

            var idxA = (_detector.PeekOutput(0) as Tensor<int>).ReadbackAndCloneAsync();
            var scoreA = (_detector.PeekOutput(1) as Tensor<float>).ReadbackAndCloneAsync();
            var boxA = (_detector.PeekOutput(2) as Tensor<float>).ReadbackAndCloneAsync();
            using var idxT = await idxA;
            using var scoreT = await scoreA;
            using var box = await boxA;
            if (_ct.IsCancellationRequested) throw new OperationCanceledException();

            if (scoreT[0] < DetectorThreshold) { Publish(false); return; }

            int idx = idxT[0];
            var anchor = DetectorSize * new float2(_anchors[idx, 0], _anchors[idx, 1]);
            var centre = anchor + new float2(box[0, 0, 0], box[0, 0, 1]);
            float boxSize = math.max(box[0, 0, 2], box[0, 0, 3]);
            var kp0 = anchor + new float2(box[0, 0, 4], box[0, 0, 5]);   // wrist
            var kp2 = anchor + new float2(box[0, 0, 8], box[0, 0, 9]);   // middle finger base
            var delta = kp2 - kp0;
            var up = delta / math.max(1e-5f, math.length(delta));
            float rotation = 0.5f * Mathf.PI - math.atan2(delta.y, delta.x);
            centre += 0.5f * boxSize * up;
            boxSize *= 2.6f;

            var origin = new float2(0.5f * LandmarkerSize, 0.5f * LandmarkerSize);
            float s2 = boxSize / LandmarkerSize;
            var M2 = Mul(M, Mul(Mul(Mul(Translation(centre), Scale(new float2(s2, -s2))), Rotation(rotation)), Translation(-origin)));
            Sample(tex, _landmarkerInput, M2);
            _landmarker.Schedule(_landmarkerInput);

            // Outputs (verified on import): 0 = Identity 21x3 landmarks, 1 = Identity_1 hand presence.
            var lmA = (_landmarker.PeekOutput(0) as Tensor<float>).ReadbackAndCloneAsync();
            var presA = (_landmarker.PeekOutput(1) as Tensor<float>).ReadbackAndCloneAsync();
            using var lm = await lmA;
            using var pres = await presA;
            if (_ct.IsCancellationRequested) throw new OperationCanceledException();

            if (pres[0] < PresenceThreshold) { Publish(false); return; }

            bool flipY = Camera != null && Camera.videoVerticallyMirrored;
            for (int i = 0; i < NumKeypoints; i++)
            {
                var p = Mul(M2, new float2(lm[3 * i], lm[3 * i + 1]));
                float u = 1f - p.x / w;               // mirror like a selfie
                float v = flipY ? 1f - p.y / h : p.y / h;
                Landmarks[i] = new Vector2(u, v);
            }
            Publish(true);
        }

        void Publish(bool visible)
        {
            HandVisible = visible;
            ResultId++;
        }

        void Sample(Texture src, Tensor<float> dst, float2x3 M)
        {
            var data = ComputeTensorData.Pin(dst, false);
            _sampler.SetTexture(_kernel, "X_tex2D", src);
            _sampler.SetBuffer(_kernel, "Optr", data.buffer);
            _sampler.SetInt("O_height", dst.shape[1]);
            _sampler.SetInt("O_width", dst.shape[2]);
            _sampler.SetInt("O_channels", dst.shape[3]);
            _sampler.SetInt("X_height", src.height);
            _sampler.SetInt("X_width", src.width);
            _sampler.SetMatrix("affineMatrix", new Matrix4x4(new Vector4(M[0][0], M[0][1]), new Vector4(M[1][0], M[1][1]), new Vector4(M[2][0], M[2][1]), Vector4.zero));
            int groups = (dst.shape[1] + 7) / 8;
            _sampler.Dispatch(_kernel, groups, groups, 1);
        }

        void OnDestroy()
        {
            if (Camera != null) { Camera.Stop(); Destroy(Camera); Camera = null; }
            // Workers may still have readbacks in flight; disposing here is safe because
            // Detect checks the cancellation token before touching them again.
            _detector?.Dispose(); _landmarker?.Dispose();
            _detectorInput?.Dispose(); _landmarkerInput?.Dispose();
        }

        // ---- 2x3 affine helpers (column-major float2x3, as in the Unity sample) ----
        static float2x3 Mul(float2x3 a, float2x3 b) => new float2x3(
            a[0][0] * b[0][0] + a[1][0] * b[0][1],
            a[0][0] * b[1][0] + a[1][0] * b[1][1],
            a[0][0] * b[2][0] + a[1][0] * b[2][1] + a[2][0],
            a[0][1] * b[0][0] + a[1][1] * b[0][1],
            a[0][1] * b[1][0] + a[1][1] * b[1][1],
            a[0][1] * b[2][0] + a[1][1] * b[2][1] + a[2][1]);

        static float2 Mul(float2x3 a, float2 b) => new float2(
            a[0][0] * b.x + a[1][0] * b.y + a[2][0],
            a[0][1] * b.x + a[1][1] * b.y + a[2][1]);

        static float2x3 Rotation(float t) { float s = math.sin(t), c = math.cos(t); return new float2x3(c, -s, 0, s, c, 0); }
        static float2x3 Translation(float2 d) => new float2x3(1, 0, d.x, 0, 1, d.y);
        static float2x3 Scale(float2 s) => new float2x3(s.x, 0, 0, 0, s.y, 0);

        static float[,] LoadAnchors(string csv)
        {
            var a = new float[NumAnchors, 4];
            var lines = csv.Split('\n');
            for (int i = 0; i < NumAnchors; i++)
            {
                var v = lines[i].Split(',');
                for (int j = 0; j < 4; j++) a[i, j] = float.Parse(v[j], CultureInfo.InvariantCulture);
            }
            return a;
        }
    }
}

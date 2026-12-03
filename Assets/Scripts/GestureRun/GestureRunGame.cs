using System;
using System.Collections.Generic;
using MechChess.Multiplayer;
using MechChess.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace MechChess.GestureRun
{
    /// <summary>
    /// "Săn Vàng" — side-scrolling runner controlled with webcam hand gestures (keyboard fallback).
    /// Flick the hand up to jump, close it into a fist to throw an axe. Gold earned goes to the shop wallet.
    /// Self-contained overlay: GestureRunGame.Open() builds everything, closing destroys it.
    /// Art: Kenney.nl (CC0), icons game-icons.net (CC BY 3.0), hand models Google MediaPipe (Apache-2.0).
    /// </summary>
    public class GestureRunGame : MonoBehaviour
    {
        public static GestureRunGame Instance { get; private set; }

        public static void Open()
        {
            if (Instance != null) return;
            new GameObject("GestureRunGame").AddComponent<GestureRunGame>();
        }

        // ------------------------------------------------------------------ tuning
        const float RefH = 1080f;
        const float GroundY = 150f;
        const float PlayerX = 360f;
        const float Gravity = 4300f;
        const float JumpV = 1750f;
        const float StartSpeed = 560f;
        const float MaxSpeed = 980f;
        const float AxeSpeed = 1500f;
        const int MaxLives = 3;
        const int StartAxes = 3;
        const int MaxAxes = 9;
        const float Invulnerable = 1.4f;
        const float JumpBuffer = 0.15f;
        const int RewardCap = 999;
        const string BestKey = "gr.best_m";
        // puppet control: the strings carry the hero
        const float MaxLift = 400f;            // world units the strings can lift the hero
        const float PuppetMinX = 240f, PuppetMaxX = 660f;
        const float StaminaDrain = 0.30f;      // per second while lifted (~3.3 s of hang time)
        const float StaminaRecharge = 0.50f;   // per second on the ground
        const float StaminaResume = 0.35f;     // strings grip again after a slip once refilled to this
        const float GameScale = 0.75f;   // world units -> screen; bottom half (540 px) shows 720 world units
        // finger tip landmark -> point on the hero (hero-local, pivot at the feet)
        static readonly int[] StringTips = { 4, 8, 12, 16, 20 };
        static readonly Vector2[] StringAnchors = { new Vector2(-62, 112), new Vector2(-26, 228), new Vector2(4, 236), new Vector2(34, 226), new Vector2(64, 116) };

        enum Phase { Intro, Countdown, Playing, Paused, Over }
        enum Kind { Spikes, Saw, Fence, Zombie, SlimeFire, SlimeSpike, Bee, Fly, Coin, AxePickup, Heart, Axe }

        class Ent
        {
            public Kind kind;
            public RectTransform rt;
            public Image img;
            public RectTransform glow;
            public float x, y, vx, vy, w, h, t, baseY, dieT, dispH;
            public bool centered; // y is the centre (spinning saw) instead of the feet
            public Sprite[] frames;
            public float fps;
            public bool dead, flip;
            public bool Enemy => kind == Kind.Zombie || kind == Kind.SlimeFire || kind == Kind.SlimeSpike || kind == Kind.Bee || kind == Kind.Fly;
            public bool Hazard => kind == Kind.Spikes || kind == Kind.Saw || kind == Kind.Fence;
            public bool Pickup => kind == Kind.Coin || kind == Kind.AxePickup || kind == Kind.Heart;
        }

        struct Particle { public RectTransform rt; public Image img; public Vector2 p, v; public float life, max, size, spin; public Color c; public float grav; }

        // ------------------------------------------------------------------ state
        Phase _phase = Phase.Intro;
        HandTracker _tracker;
        readonly HandGestures _gestures = new HandGestures();
        int _lastResult = -1;
        AudioSource _audio;
        readonly Dictionary<string, AudioClip> _clips = new Dictionary<string, AudioClip>();
        readonly Dictionary<string, Sprite> _sprites = new Dictionary<string, Sprite>();

        float _speed, _time, _distance, _nextSpawn, _countdown, _shake, _hintT, _flashT, _overT;
        float _py, _pvy, _invuln, _throwAnim, _hurtAnim, _jumpRequest = -10f, _runAnim;
        bool _grounded = true;
        int _lives, _axes, _coins, _kills, _reward;
        bool _keyboardMode;
        bool _practiceJump, _practiceThrow;
        readonly List<Ent> _ents = new List<Ent>();
        readonly List<Particle> _parts = new List<Particle>();
        readonly Stack<Image> _partPool = new Stack<Image>();
        System.Random _rng = new System.Random();

        // ------------------------------------------------------------------ UI refs
        Canvas _canvas;
        RectTransform _root, _world, _entLayer, _fxLayer, _hud, _overlay, _gameArea, _camArea, _stringLayer;
        RawImage _camAmbient;
        RectTransform[][] _strings;
        float _tension, _lean, _px = PlayerX, _stamina = 1f;
        bool _slipping;
        RectTransform _staminaFill; Image _staminaFillImg; GameObject _staminaGo;
        RawImage _clouds, _far, _mid, _near, _ground;
        RectTransform _player; Image _playerImg; RectTransform _playerShadow;
        Image[] _hearts = new Image[MaxLives];
        Text _coinTxt, _axeTxt, _distTxt, _bestTxt, _hintTxt, _flashTxt, _countTxt;
        GameObject _introPanel, _pausePanel, _overPanel, _hudGo;
        Text _camStatus, _practiceJumpTxt, _practiceThrowTxt, _gestureTxt, _overStats, _overReward, _overTitle;
        Image _practiceJumpIcon, _practiceThrowIcon;
        Button _startBtn;
        // webcam preview
        RectTransform _camBox; RawImage _camImg; Image _camFrame;
        readonly RectTransform[] _dots = new RectTransform[HandTracker.NumKeypoints];
        RectTransform[] _bones;
        static readonly int[] Bones = { 0,1, 1,2, 2,3, 3,4, 0,5, 5,6, 6,7, 7,8, 5,9, 9,10, 10,11, 11,12, 9,13, 13,14, 14,15, 15,16, 13,17, 17,18, 18,19, 19,20, 0,17 };

        Sprite[] _heroRun, _zombieWalk, _beeFly, _flyFly, _slimeFire, _slimeSpike;

        float W => _world != null ? _world.rect.width : 1920f;

        // =================================================================== lifecycle
        void Awake()
        {
            Instance = this;
            _audio = gameObject.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            LoadArt();
            BuildUI();
            _tracker = gameObject.AddComponent<HandTracker>();
            ShowIntro();
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (_canvas != null) Destroy(_canvas.gameObject);
        }

        void Close() => Destroy(gameObject);

        // =================================================================== assets
        Sprite S(string name)
        {
            if (_sprites.TryGetValue(name, out var s)) return s;
            s = Resources.Load<Sprite>("GestureRun/" + name);
            if (s == null) Debug.LogWarning("[GestureRun] missing sprite " + name);
            _sprites[name] = s;
            return s;
        }

        Sprite[] Seq(params string[] names)
        {
            var a = new Sprite[names.Length];
            for (int i = 0; i < names.Length; i++) a[i] = S(names[i]);
            return a;
        }

        void LoadArt()
        {
            _heroRun = Seq("gr_hero_run0", "gr_hero_run1", "gr_hero_run2", "gr_hero_run1");
            _zombieWalk = Seq("gr_zombie_walk0", "gr_zombie_walk1", "gr_zombie_walk2", "gr_zombie_walk3", "gr_zombie_walk4", "gr_zombie_walk5", "gr_zombie_walk6", "gr_zombie_walk7");
            _beeFly = Seq("gr_e_bee_a", "gr_e_bee_b");
            _flyFly = Seq("gr_e_fly_a", "gr_e_fly_b");
            _slimeFire = Seq("gr_e_slime_fire_walk_a", "gr_e_slime_fire_walk_b");
            _slimeSpike = Seq("gr_e_slime_spike_walk_a", "gr_e_slime_spike_walk_b");
            foreach (var n in new[] { "jump", "throw", "coin", "hurt", "bump", "disappear", "magic", "select", "gem", "jump-high" })
                _clips[n] = Resources.Load<AudioClip>("GestureRun/sfx/gr_sfx_" + n);
        }

        void Sfx(string n, float vol = 0.8f)
        {
            if (!AegisAudioManager.IsSFXEnabled()) return;
            if (_clips.TryGetValue(n, out var c) && c != null) _audio.PlayOneShot(c, vol);
        }

        // =================================================================== UI construction
        static RectTransform Rt(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        static RectTransform Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            return rt;
        }

        static RectTransform Place(RectTransform rt, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            return rt;
        }

        Image Img(string name, Transform parent, Sprite sp, Color? c = null, bool raycast = false)
        {
            var rt = Rt(name, parent);
            var im = rt.gameObject.AddComponent<Image>();
            im.sprite = sp;
            im.color = c ?? Color.white;
            im.raycastTarget = raycast;
            return im;
        }

        Text Txt(Transform parent, string s, int size, Color c, TextAnchor align, bool title = false, bool shadow = true)
        {
            var rt = Rt("Text", parent);
            var t = rt.gameObject.AddComponent<Text>();
            t.font = title ? AegisFonts.Title : AegisFonts.Bold;
            t.fontSize = size;
            t.color = c;
            t.alignment = align;
            t.text = s;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            if (shadow)
            {
                var o = rt.gameObject.AddComponent<Outline>();
                o.effectColor = new Color(0.08f, 0.04f, 0.1f, 0.9f);
                o.effectDistance = new Vector2(2.5f, -2.5f);
            }
            return t;
        }

        RawImage Layer(string name, string tex, float height, float y, Color? tint = null)
        {
            var rt = Rt(name, _world);
            var ri = rt.gameObject.AddComponent<RawImage>();
            ri.texture = Resources.Load<Texture2D>("GestureRun/" + tex);
            ri.color = tint ?? Color.white;
            ri.raycastTarget = false;
            rt.anchorMin = new Vector2(0, 0); rt.anchorMax = new Vector2(1, 0);
            rt.pivot = new Vector2(0.5f, 0);
            rt.anchoredPosition = new Vector2(0, y);
            rt.sizeDelta = new Vector2(0, height);
            return ri;
        }

        Button Btn(Transform parent, string label, Vector2 pos, Vector2 size, Action onClick, bool primary = false)
        {
            var im = Img("Btn_" + label, parent, MedievalUIAssetLoader.GetSprite(primary ? "btn_hex_gold_radiant" : "btn_blank_dark_gold") ?? S("gr_panel"), null, true);
            im.type = Image.Type.Sliced;
            Place(im.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos, size);
            var b = im.gameObject.AddComponent<Button>();
            b.targetGraphic = im;
            b.onClick.AddListener(() => { AegisAudioManager.PlayButtonClick(); onClick(); });
            im.gameObject.AddComponent<MenuButtonEffect>();
            var t = Txt(im.transform, label, primary ? 34 : 30, primary ? new Color(0.22f, 0.12f, 0.02f) : new Color(1f, 0.92f, 0.7f), TextAnchor.MiddleCenter, false, !primary);
            Stretch(t.rectTransform);
            return b;
        }

        RectTransform Panel(Transform parent, Vector2 size, Vector2 pos)
        {
            var im = Img("Panel", parent, S("gr_panel"), null, true);
            im.type = Image.Type.Sliced;
            return Place(im.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos, size);
        }

        void BuildUI()
        {
            var cgo = new GameObject("GestureRunCanvas", typeof(RectTransform));
            _canvas = cgo.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 500;
            var scaler = cgo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, RefH);
            scaler.matchWidthOrHeight = 1f;
            cgo.AddComponent<GraphicRaycaster>();
            _root = (RectTransform)cgo.transform;

            // puppet layout: the player's webcam on the top half, the game on the bottom half,
            // strings drawn across both from the real finger tips to the hero.
            _camArea = Rt("CamArea", _root);
            _camArea.anchorMin = new Vector2(0, 0.5f); _camArea.anchorMax = Vector2.one;
            _camArea.offsetMin = _camArea.offsetMax = Vector2.zero;
            _camArea.gameObject.AddComponent<RectMask2D>();
            _camAmbient = Stretch(Rt("Ambient", _camArea)).gameObject.AddComponent<RawImage>(); // also blocks clicks to the menu below
            _camAmbient.color = new Color(0.10f, 0.08f, 0.14f);

            _gameArea = Rt("GameArea", _root);
            _gameArea.anchorMin = Vector2.zero; _gameArea.anchorMax = new Vector2(1, 0.5f);
            _gameArea.offsetMin = _gameArea.offsetMax = Vector2.zero;
            _gameArea.gameObject.AddComponent<RectMask2D>();
            var divider = Img("Divider", _root, null, new Color(0.84f, 0.67f, 0.35f));
            divider.rectTransform.anchorMin = new Vector2(0, 0.5f); divider.rectTransform.anchorMax = new Vector2(1, 0.5f);
            divider.rectTransform.sizeDelta = new Vector2(0, 4);

            // world (gets the screen shake offset); authored in 1080-tall units and scaled into the game area
            _world = Rt("World", _gameArea);
            _world.anchorMin = _world.anchorMax = Vector2.zero;
            _world.pivot = Vector2.zero;
            _world.localScale = Vector3.one * GameScale;
            _world.sizeDelta = new Vector2(1920f / GameScale, RefH);
            var sky = Stretch(Rt("Sky", _world)).gameObject.AddComponent<RawImage>(); // also blocks clicks to the menu below
            sky.texture = Resources.Load<Texture2D>("GestureRun/gr_sky");
            sky.color = sky.texture != null ? Color.white : new Color(0.3f, 0.2f, 0.4f);
            var sun = Img("Sun", _world, S("gr_sun"));
            Place(sun.rectTransform, new Vector2(0.72f, 0), new Vector2(0.5f, 0.5f), new Vector2(0, GroundY + 330), new Vector2(520, 520));
            _clouds = Layer("Clouds", "gr_clouds", 760, 380);
            _far = Layer("Far", "gr_far", 512, GroundY - 30);
            _mid = Layer("Mid", "gr_mid", 470, GroundY - 40);
            _near = Layer("Near", "gr_near", 200, GroundY - 18);
            _ground = Layer("Ground", "gr_ground", GroundY + 20, 0);

            _entLayer = Stretch(Rt("Entities", _world));
            var shadow = Img("Shadow", _world, S("gr_shadow"));
            _playerShadow = shadow.rectTransform;
            _playerImg = Img("Hero", _world, S("gr_hero_idle"));
            _player = Place(_playerImg.rectTransform, Vector2.zero, new Vector2(0.5f, 0), new Vector2(PlayerX, GroundY), new Vector2(186, 243));
            Place(_playerShadow, Vector2.zero, new Vector2(0.5f, 0.5f), new Vector2(PlayerX, GroundY + 6), new Vector2(130, 30));
            _fxLayer = Stretch(Rt("FX", _world));

            BuildHud();
            BuildCamBox();
            _stringLayer = Stretch(Rt("Strings", _root));
            _strings = new RectTransform[StringTips.Length][];
            for (int i = 0; i < _strings.Length; i++)
            {
                _strings[i] = new RectTransform[StringSegments];
                for (int k = 0; k < StringSegments; k++)
                {
                    var seg = Img("String", _stringLayer, null, new Color(1f, 0.95f, 0.82f, 0.9f));
                    seg.rectTransform.pivot = new Vector2(0, 0.5f);
                    _strings[i][k] = seg.rectTransform;
                }
            }
            _overlay = Stretch(Rt("Overlay", _root));
            BuildIntro();
            BuildPause();
            BuildOver();
            Canvas.ForceUpdateCanvases();
            _world.sizeDelta = new Vector2(_gameArea.rect.width / GameScale, RefH);
            ScrollLayers(0f); // fix uv aspect before first frame
        }

        void BuildHud()
        {
            _hud = Stretch(Rt("HUD", _gameArea));
            _hudGo = _hud.gameObject;

            var bar = Img("StatsBar", _hud, S("gr_panel"));
            bar.type = Image.Type.Sliced;
            Place(bar.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(28, -24), new Vector2(560, 92));
            for (int i = 0; i < MaxLives; i++)
            {
                _hearts[i] = Img("Heart" + i, bar.transform, S("gr_t_hud_heart"));
                Place(_hearts[i].rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(18 + i * 58, 0), new Vector2(62, 62));
            }
            var coin = Img("CoinIcon", bar.transform, S("gr_t_hud_coin"));
            Place(coin.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(205, 0), new Vector2(58, 58));
            _coinTxt = Txt(bar.transform, "0", 38, new Color(1f, 0.86f, 0.4f), TextAnchor.MiddleLeft);
            Place(_coinTxt.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(262, 0), new Vector2(120, 60));
            var axe = Img("AxeIcon", bar.transform, S("gr_axe"));
            Place(axe.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(380, 0), new Vector2(66, 66));
            _axeTxt = Txt(bar.transform, "x3", 38, Color.white, TextAnchor.MiddleLeft);
            Place(_axeTxt.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(448, 0), new Vector2(110, 60));

            var stBg = Img("StaminaBar", _hud, S("gr_panel"));
            stBg.type = Image.Type.Sliced;
            Place(stBg.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(28, -124), new Vector2(420, 52));
            _staminaGo = stBg.gameObject;
            var stLbl = Txt(stBg.transform, "SỨC DÂY", 22, new Color(1f, 0.9f, 0.7f), TextAnchor.MiddleLeft);
            Place(stLbl.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(18, 0), new Vector2(130, 40));
            var track = Img("Track", stBg.transform, null, new Color(0.1f, 0.07f, 0.12f, 0.9f));
            Place(track.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(140, 0), new Vector2(262, 18));
            _staminaFillImg = Img("Fill", track.transform, null, new Color(1f, 0.8f, 0.35f));
            _staminaFill = Place(_staminaFillImg.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0.5f), Vector2.zero, new Vector2(262, 18));

            _distTxt = Txt(_hud, "0 m", 64, Color.white, TextAnchor.UpperCenter, true);
            Place(_distTxt.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -18), new Vector2(500, 80));
            _bestTxt = Txt(_hud, "", 26, new Color(1f, 0.85f, 0.55f), TextAnchor.UpperCenter);
            Place(_bestTxt.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -100), new Vector2(500, 40));

            _hintTxt = Txt(_hud, "", 34, Color.white, TextAnchor.MiddleCenter);
            Place(_hintTxt.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, GroundY * 0.35f), new Vector2(1400, 60));
            _flashTxt = Txt(_hud, "", 72, new Color(1f, 0.9f, 0.45f), TextAnchor.MiddleCenter, true);
            Place(_flashTxt.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 160), new Vector2(1200, 120));
            _countTxt = Txt(_hud, "", 220, Color.white, TextAnchor.MiddleCenter, true);
            Place(_countTxt.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 60), new Vector2(600, 300));

            var pauseIcon = Img("PauseBtn", _hud, S("gr_panel"), null, true);
            pauseIcon.type = Image.Type.Sliced;
            Place(pauseIcon.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(604, -24), new Vector2(92, 92));
            var pi = Img("Icon", pauseIcon.transform, S("gr_icon_pause-button"), new Color(1f, 0.9f, 0.65f));
            Place(pi.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(56, 56));
            var pb = pauseIcon.gameObject.AddComponent<Button>();
            pb.targetGraphic = pauseIcon;
            pb.onClick.AddListener(() => { AegisAudioManager.PlayButtonClick(); SetPaused(true); });
            pauseIcon.gameObject.AddComponent<MenuButtonEffect>();
        }

        void BuildCamBox()
        {
            _camFrame = Img("CamBox", _root, S("gr_panel"));
            _camFrame.type = Image.Type.Sliced;
            _camBox = _camFrame.rectTransform;
            var inner = Rt("Inner", _camBox);
            Stretch(inner); inner.offsetMin = new Vector2(10, 10); inner.offsetMax = new Vector2(-10, -10);
            inner.gameObject.AddComponent<RectMask2D>();
            _camImg = inner.gameObject.AddComponent<RawImage>();
            _camImg.color = new Color(0.12f, 0.1f, 0.16f);
            _camImg.raycastTarget = false;

            var skel = Stretch(Rt("Skeleton", inner));
            _bones = new RectTransform[Bones.Length / 2];
            for (int i = 0; i < _bones.Length; i++)
            {
                var b = Img("Bone", skel, null, new Color(0.45f, 1f, 0.75f, 0.9f));
                b.rectTransform.anchorMin = b.rectTransform.anchorMax = Vector2.zero;
                b.rectTransform.pivot = new Vector2(0, 0.5f);
                _bones[i] = b.rectTransform;
            }
            for (int i = 0; i < _dots.Length; i++)
            {
                var d = Img("Dot", skel, S("gr_dot"), i == 0 ? new Color(1f, 0.85f, 0.3f) : Color.white);
                d.rectTransform.anchorMin = d.rectTransform.anchorMax = Vector2.zero;
                d.rectTransform.sizeDelta = new Vector2(14, 14);
                _dots[i] = d.rectTransform;
            }
            _gestureTxt = Txt(_camBox, "", 26, Color.white, TextAnchor.LowerCenter);
            Place(_gestureTxt.rectTransform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 16), new Vector2(400, 40));
        }

        void BuildIntro()
        {
            var dim = Img("IntroDim", _overlay, null, new Color(0.05f, 0.03f, 0.08f, 0.72f), true);
            Stretch(dim.rectTransform);
            _introPanel = dim.gameObject;

            var title = Txt(dim.transform, "SĂN VÀNG", 96, new Color(1f, 0.84f, 0.38f), TextAnchor.MiddleCenter, true);
            Place(title.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -40), new Vector2(1200, 120));
            var sub = Txt(dim.transform, "Điều khiển bằng cử chỉ tay trước webcam  •  vàng kiếm được dùng để mua map và avatar", 28, new Color(0.95f, 0.9f, 0.85f), TextAnchor.MiddleCenter);
            Place(sub.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -160), new Vector2(1600, 40));

            // right column: how to play
            var col = Panel(dim.transform, new Vector2(760, 600), new Vector2(380, -10));
            var h = Txt(col, "CÁCH CHƠI", 40, new Color(1f, 0.84f, 0.38f), TextAnchor.MiddleCenter, true);
            Place(h.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -24), new Vector2(700, 56));
            _practiceJumpIcon = Row(col, "gr_icon_open-palm", "NÂNG TAY LÊN", "dây nhấc nhân vật qua chông, cưa, kẻ địch", -160, out _practiceJumpTxt);
            _practiceThrowIcon = Row(col, "gr_icon_fist", "NẮM TAY LẠI", "để ném rìu vào kẻ địch (nhặt rìu dọc đường)", -300, out _practiceThrowTxt);
            var kb = Img("KbIcon", col, S("gr_icon_keyboard"), new Color(1f, 1f, 1f, 0.7f));
            Place(kb.rectTransform, new Vector2(0, 1), new Vector2(0, 0.5f), new Vector2(46, -430), new Vector2(64, 64));
            var kbt = Txt(col, "Bàn phím: Space = nhảy, F = ném rìu, Esc = tạm dừng", 24, new Color(0.9f, 0.85f, 0.8f), TextAnchor.MiddleLeft, false, false);
            Place(kbt.rectTransform, new Vector2(0, 1), new Vector2(0, 0.5f), new Vector2(130, -430), new Vector2(600, 40));
            var tip = Txt(col, "Đưa tay trái/phải để lùi/tiến. Treo lâu trên cao sẽ hết SỨC DÂY và bị rơi.", 22, new Color(0.85f, 0.8f, 0.75f, 0.85f), TextAnchor.MiddleLeft, false, false);
            Place(tip.rectTransform, new Vector2(0, 1), new Vector2(0, 0.5f), new Vector2(46, -510), new Vector2(680, 40));

            _camStatus = Txt(dim.transform, "Đang mở webcam…", 30, Color.white, TextAnchor.MiddleCenter);
            Place(_camStatus.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-420, -330), new Vector2(760, 44));

            _startBtn = Btn(dim.transform, "BẮT ĐẦU", new Vector2(160, -420), new Vector2(380, 104), StartRun, true);
            Btn(dim.transform, "THOÁT", new Vector2(560, -420), new Vector2(300, 92), Close);
        }

        Image Row(RectTransform parent, string icon, string head, string body, float y, out Text state)
        {
            var bg = Img("IconBg", parent, S("gr_glow"), new Color(1f, 0.8f, 0.4f, 0.25f));
            Place(bg.rectTransform, new Vector2(0, 1), new Vector2(0.5f, 0.5f), new Vector2(98, y), new Vector2(150, 150));
            var ic = Img("Icon", parent, S(icon), Color.white);
            Place(ic.rectTransform, new Vector2(0, 1), new Vector2(0.5f, 0.5f), new Vector2(98, y), new Vector2(96, 96));
            var t1 = Txt(parent, head, 36, Color.white, TextAnchor.MiddleLeft, true);
            Place(t1.rectTransform, new Vector2(0, 1), new Vector2(0, 0.5f), new Vector2(180, y + 24), new Vector2(400, 50));
            var t2 = Txt(parent, body, 24, new Color(0.9f, 0.85f, 0.8f), TextAnchor.MiddleLeft, false, false);
            Place(t2.rectTransform, new Vector2(0, 1), new Vector2(0, 0.5f), new Vector2(180, y - 22), new Vector2(560, 40));
            state = Txt(parent, "thử ngay", 24, new Color(1f, 1f, 1f, 0.55f), TextAnchor.MiddleRight);
            Place(state.rectTransform, new Vector2(1, 1), new Vector2(1, 0.5f), new Vector2(-36, y + 24), new Vector2(200, 40));
            return ic;
        }

        void BuildPause()
        {
            var dim = Img("PauseDim", _overlay, null, new Color(0.05f, 0.03f, 0.08f, 0.7f), true);
            Stretch(dim.rectTransform);
            _pausePanel = dim.gameObject;
            var p = Panel(dim.transform, new Vector2(620, 560), Vector2.zero);
            var t = Txt(p, "TẠM DỪNG", 64, new Color(1f, 0.84f, 0.38f), TextAnchor.MiddleCenter, true);
            Place(t.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -40), new Vector2(600, 90));
            Btn(p, "TIẾP TỤC", new Vector2(0, 60), new Vector2(420, 100), () => SetPaused(false), true);
            Btn(p, "CHƠI LẠI", new Vector2(0, -60), new Vector2(380, 90), () => { _pausePanel.SetActive(false); StartRun(); });
            Btn(p, "VỀ MENU", new Vector2(0, -170), new Vector2(380, 90), Close);
            _pausePanel.SetActive(false);
        }

        void BuildOver()
        {
            var dim = Img("OverDim", _overlay, null, new Color(0.05f, 0.03f, 0.08f, 0.72f), true);
            Stretch(dim.rectTransform);
            _overPanel = dim.gameObject;
            var p = Panel(dim.transform, new Vector2(820, 720), Vector2.zero);
            _overTitle = Txt(p, "KẾT THÚC", 72, new Color(1f, 0.84f, 0.38f), TextAnchor.MiddleCenter, true);
            Place(_overTitle.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -40), new Vector2(800, 100));
            _overStats = Txt(p, "", 34, Color.white, TextAnchor.UpperCenter);
            _overStats.lineSpacing = 1.25f;
            Place(_overStats.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -160), new Vector2(760, 240));
            var coin = Img("RewardCoin", p, S("gr_t_hud_coin"));
            Place(coin.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-150, -110), new Vector2(84, 84));
            _overReward = Txt(p, "+0", 76, new Color(1f, 0.86f, 0.35f), TextAnchor.MiddleLeft, true);
            Place(_overReward.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0, 0.5f), new Vector2(-96, -110), new Vector2(400, 100));
            Btn(p, "CHƠI LẠI", new Vector2(-190, -270), new Vector2(340, 100), () => { _overPanel.SetActive(false); StartRun(); }, true);
            Btn(p, "VỀ MENU", new Vector2(190, -270), new Vector2(320, 92), Close);
            _overPanel.SetActive(false);
        }

        // =================================================================== flow
        void ShowIntro()
        {
            _phase = Phase.Intro;
            _hudGo.SetActive(false);
            _introPanel.SetActive(true);
            _camBox.SetParent(_introPanel.transform, false);
            Place(_camBox, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-420, -10), new Vector2(760, 570));
            ResetRun();
        }

        void StartRun()
        {
            ResetRun();
            _introPanel.SetActive(false);
            _overPanel.SetActive(false);
            _pausePanel.SetActive(false);
            _hudGo.SetActive(true);
            _camBox.SetParent(_camArea, false);
            Place(_camBox, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(700, 532));
            _phase = Phase.Countdown;
            _countdown = 3f;
            _hintT = 9f;
            _keyboardMode = _tracker.Status != HandTracker.State.Running && _tracker.Status != HandTracker.State.Starting;
            int best = PlayerPrefs.GetInt(BestKey, 0);
            _bestTxt.text = best > 0 ? "Kỷ lục: " + best + " m" : "";
            Sfx("jump-high", 0.6f);
        }

        void ResetRun()
        {
            for (int i = _ents.Count - 1; i >= 0; i--) Kill(i);
            for (int i = 0; i < _parts.Count; i++) Recycle(_parts[i].img);
            _parts.Clear();
            _speed = StartSpeed; _time = 0; _distance = 0; _nextSpawn = 700f;
            _py = 0; _pvy = 0; _grounded = true; _invuln = 0; _throwAnim = 0; _hurtAnim = 0;
            _lives = MaxLives; _axes = StartAxes; _coins = 0; _kills = 0; _reward = 0;
            _shake = 0; _flashT = 0; _jumpRequest = -10f;
            _px = PlayerX; _stamina = 1f; _slipping = false; _tension = 0f;
            _gestures.Reset();
            _flashTxt.text = ""; _countTxt.text = ""; _hintTxt.text = "";
            _playerImg.color = Color.white;
            UpdateHud();
        }

        void SetPaused(bool on)
        {
            if (on && (_phase == Phase.Playing || _phase == Phase.Countdown)) { _phase = Phase.Paused; _pausePanel.SetActive(true); }
            else if (!on && _phase == Phase.Paused) { _pausePanel.SetActive(false); _phase = Phase.Countdown; _countdown = 1.5f; }
        }

        void GameOver()
        {
            _phase = Phase.Over;
            _overT = 0;
            int meters = Mathf.FloorToInt(_distance / 100f);
            _reward = ComputeReward(meters, _coins, _kills);
            if (_reward > 0)
            {
                if (UserAccountManager.Instance != null) UserAccountManager.Instance.AddGold(_reward);
                else AegisMech.UI.AegisPrefs.Coins = AegisMech.UI.AegisPrefs.Coins + _reward;
            }
            int best = PlayerPrefs.GetInt(BestKey, 0);
            bool record = meters > best;
            if (record) { PlayerPrefs.SetInt(BestKey, meters); PlayerPrefs.Save(); }

            _overTitle.text = record ? "KỶ LỤC MỚI!" : "KẾT THÚC";
            _overStats.text = $"Quãng đường: <color=#ffd866>{meters} m</color>{(record ? "" : $"   (kỷ lục {best} m)")}\n" +
                              $"Xu nhặt được: <color=#ffd866>{_coins}</color>     Hạ gục: <color=#ffd866>{_kills}</color>";
            _overReward.text = "+" + _reward + " vàng";
            _overPanel.SetActive(true);
            Sfx(record ? "magic" : "disappear");
        }

        /// Palm height in the webcam (0 bottom .. 1 top) -> how far the strings lift the hero (0..1).
        /// The lower third is "resting", so a relaxed hand keeps the hero on the ground.
        public static float PuppetLift(float palmY) => Mathf.InverseLerp(0.35f, 0.75f, palmY);

        /// Gold for a run. Kept separate so the economy can be checked in isolation.
        public static int ComputeReward(int meters, int coins, int kills)
        {
            return Mathf.Clamp(coins + kills * 3 + meters / 10, 0, RewardCap);
        }

        // =================================================================== update
        void Update()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 1f / 30f);
            _world.sizeDelta = new Vector2(_gameArea.rect.width / GameScale, RefH); // follow the window's aspect
            UpdateCamBox();
            bool gJump = false, gThrow = false;
            if (_tracker.ResultId != _lastResult)
            {
                _lastResult = _tracker.ResultId;
                _gestures.Feed(Time.unscaledTime, _tracker.HandVisible, _tracker.Landmarks, out gJump, out gThrow);
            }
            var kb = Keyboard.current;
            bool kJump = kb != null && (kb.spaceKey.wasPressedThisFrame || kb.wKey.wasPressedThisFrame || kb.upArrowKey.wasPressedThisFrame);
            bool kThrow = kb != null && (kb.fKey.wasPressedThisFrame || kb.jKey.wasPressedThisFrame || kb.xKey.wasPressedThisFrame);
            bool esc = kb != null && kb.escapeKey.wasPressedThisFrame;
            var ts = Touchscreen.current;
            if (ts != null && ts.primaryTouch.press.wasPressedThisFrame && _phase == Phase.Playing)
            {
                // shortcut: simple touch fallback (left half jump / right half throw); no gesture camera on mobile yet.
                if (ts.primaryTouch.position.ReadValue().x < Screen.width * 0.5f) kJump = true; else kThrow = true;
            }
            bool puppet = Puppet;
            bool jump = !puppet && (gJump || kJump), doThrow = gThrow || kThrow;

            switch (_phase)
            {
                case Phase.Intro:
                    UpdateIntro(kJump || (_tracker.HandVisible && PuppetLift(_gestures.PalmCentre.y) > 0.6f), gThrow || kThrow);
                    ScrollLayers(dt * 0.35f * StartSpeed);
                    AnimatePlayerIdle(dt);
                    if (kb != null && kb.enterKey.wasPressedThisFrame && !kb.altKey.isPressed) StartRun();
                    if (esc) Close();
                    break;
                case Phase.Countdown:
                    _countdown -= dt;
                    _countTxt.text = _countdown > 0 ? Mathf.CeilToInt(_countdown).ToString() : "";
                    _countTxt.rectTransform.localScale = Vector3.one * (1f + 0.4f * (_countdown % 1f));
                    AnimatePlayerIdle(dt);
                    if (_countdown <= 0) { _phase = Phase.Playing; Flash("CHẠY!"); }
                    if (esc) SetPaused(true);
                    break;
                case Phase.Playing:
                    if (esc) { SetPaused(true); break; }
                    if (jump) { _jumpRequest = _time; _tension = 1f; if (gJump) GestureFlash("NHẢY!"); }
                    if (doThrow) { TryThrow(); _tension = Mathf.Max(_tension, 0.6f); if (gThrow) GestureFlash("NÉM!"); }
                    Step(dt);
                    break;
                case Phase.Paused:
                    if (esc) SetPaused(false);
                    break;
                case Phase.Over:
                    UpdateParticles(dt);
                    _overT += dt;
                    if (_overT > 1f && kb != null && kb.enterKey.wasPressedThisFrame && !kb.altKey.isPressed) { _overPanel.SetActive(false); StartRun(); }
                    if (esc) Close();
                    break;
            }

            if (_flashT > 0) { _flashT -= dt; _flashTxt.color = new Color(1f, 0.9f, 0.45f, Mathf.Clamp01(_flashT * 2f)); if (_flashT <= 0) _flashTxt.text = ""; }
            _shake = Mathf.Max(0, _shake - dt * 3f);
            UpdateStrings(dt);
            _world.anchoredPosition = _shake > 0 ? UnityEngine.Random.insideUnitCircle * 22f * _shake : Vector2.zero;
        }

        bool Puppet => _tracker.HandVisible && _tracker.Status == HandTracker.State.Running;

        void UpdateIntro(bool jumped, bool threw)
        {
            if (jumped && !_practiceJump) { _practiceJump = true; Sfx("jump"); }
            if (threw && !_practiceThrow) { _practiceThrow = true; Sfx("throw"); }
            _practiceJumpTxt.text = _practiceJump ? "✓ ĐÃ NHẬN" : "thử ngay";
            _practiceJumpTxt.color = _practiceJump ? new Color(0.5f, 1f, 0.6f) : new Color(1f, 1f, 1f, 0.55f);
            _practiceJumpIcon.color = _practiceJump ? new Color(0.6f, 1f, 0.7f) : Color.white;
            _practiceThrowTxt.text = _practiceThrow ? "✓ ĐÃ NHẬN" : "thử ngay";
            _practiceThrowTxt.color = _practiceThrow ? new Color(0.5f, 1f, 0.6f) : new Color(1f, 1f, 1f, 0.55f);
            _practiceThrowIcon.color = _practiceThrow ? new Color(0.6f, 1f, 0.7f) : Color.white;

            switch (_tracker.Status)
            {
                case HandTracker.State.Starting: _camStatus.text = "Đang mở webcam…"; break;
                case HandTracker.State.Running:
                    _camStatus.text = _tracker.HandVisible ? "<color=#8dffa8>Đã thấy bàn tay — thử hất tay và nắm tay</color>" : "Giơ một bàn tay vào khung hình";
                    break;
                default: _camStatus.text = "<color=#ff9a8a>" + _tracker.StatusDetail + "</color> — vẫn chơi được bằng bàn phím"; break;
            }
        }

        void UpdateCamBox()
        {
            var cam = _tracker.Camera;
            bool live = cam != null && cam.width > 16;
            if (live && _camImg.texture != cam)
            {
                _camImg.texture = cam;
                _camImg.color = Color.white;
                // mirror horizontally like a selfie
                _camImg.uvRect = cam.videoVerticallyMirrored ? new Rect(1, 1, -1, -1) : new Rect(1, 0, -1, 1);
            }
            if (live)
            {
                if (_camAmbient.texture != cam) { _camAmbient.texture = cam; _camAmbient.color = new Color(0.32f, 0.28f, 0.36f); }
                float areaAspect = _camArea.rect.width / Mathf.Max(1f, _camArea.rect.height);
                float frac = Mathf.Clamp01((cam.width / (float)cam.height) / areaAspect);
                _camAmbient.uvRect = new Rect(1, (1 - frac) * 0.5f, -1, frac); // mirrored, centre band, no distortion
            }
            if (live) // keep the frame at the webcam's aspect ratio (box is resized when it moves)
            {
                float h = _camBox.sizeDelta.y;
                _camBox.sizeDelta = new Vector2((h - 20f) * cam.width / cam.height + 20f, h);
            }

            bool show = _tracker.HandVisible;
            var inner = (RectTransform)_camImg.transform;
            Vector2 size = inner.rect.size;
            for (int i = 0; i < _dots.Length; i++)
            {
                _dots[i].gameObject.SetActive(show);
                if (show) _dots[i].anchoredPosition = Vector2.Scale(_tracker.Landmarks[i], size);
            }
            Color bone = _gestures.Fist ? new Color(1f, 0.75f, 0.3f, 0.95f) : new Color(0.45f, 1f, 0.75f, 0.9f);
            for (int i = 0; i < _bones.Length; i++)
            {
                _bones[i].gameObject.SetActive(show);
                if (!show) continue;
                Vector2 a = Vector2.Scale(_tracker.Landmarks[Bones[2 * i]], size);
                Vector2 b = Vector2.Scale(_tracker.Landmarks[Bones[2 * i + 1]], size);
                Vector2 d = b - a;
                _bones[i].anchoredPosition = a;
                _bones[i].sizeDelta = new Vector2(d.magnitude, 5f);
                _bones[i].localRotation = Quaternion.Euler(0, 0, Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg);
                _bones[i].GetComponent<Image>().color = bone;
            }

            string g;
            if (_tracker.Status != HandTracker.State.Running) g = _tracker.Status == HandTracker.State.Starting ? "Đang mở webcam…" : "Chế độ bàn phím";
            else if (!show) g = "<color=#ffb0a0>Không thấy tay</color>";
            else if (_gestures.Fist) g = "<color=#ffc560>NẮM TAY</color>";
            else if (_gestures.Open) g = "<color=#8dffa8>TAY MỞ</color>";
            else g = "Đang theo dõi…";
            _gestureTxt.text = g;
        }

        const int StringSegments = 10;

        /// The strings carry the hero: palm height lifts him, palm x moves him, hang time costs rope stamina.
        void StepPuppet(float dt)
        {
            Vector2 palm = _gestures.PalmCentre;
            float oldY = _py;
            if (_slipping)
            {
                // strings slipped: gravity wins until the grip recovers
                _pvy -= Gravity * dt;
                _py = Mathf.Max(0f, _py + _pvy * dt);
                if (_py <= 0f) _pvy = 0f;
                if (_stamina >= StaminaResume) _slipping = false;
            }
            else
            {
                float target = PuppetLift(palm.y) * MaxLift;
                _py = Mathf.Lerp(_py, target, 1f - Mathf.Exp(-dt * 10f)); // elastic strings
                _pvy = (_py - oldY) / Mathf.Max(dt, 1e-4f);
            }
            float tx = Mathf.Lerp(PuppetMinX, PuppetMaxX, Mathf.InverseLerp(0.2f, 0.8f, palm.x));
            _px = Mathf.Lerp(_px, tx, 1f - Mathf.Exp(-dt * 6f));

            bool wasGrounded = _grounded;
            _grounded = _py < 8f;
            if (_grounded && !wasGrounded && oldY > 60f) Dust(_px, GroundY, 8);
            if (!_grounded && wasGrounded) Sfx("jump", 0.5f);

            _stamina = Mathf.Clamp01(_stamina + (_py > 30f ? -StaminaDrain : StaminaRecharge) * dt);
            if (!_slipping && _stamina <= 0f)
            {
                _slipping = true;
                _pvy = 0f; _tension = 0f;
                Flash("DÂY TUỘT!");
                Sfx("bump");
            }
        }

        /// Strings from the real finger tips (webcam, top half) to the hero (game, bottom half).
        /// Slack sag + sway when idle, pulled straight when the player flicks or throws.
        void UpdateStrings(float dt)
        {
            _tension = Mathf.Max(0f, _tension - dt * 1.8f);
            // lifting the hero pulls the strings taut; a slip leaves them hanging slack
            float pull = _slipping ? 0f : Mathf.Max(_tension, Mathf.Clamp01(_py / 260f));
            bool show = _tracker.HandVisible && _phase != Phase.Intro && _camBox.parent == _camArea;
            for (int i = 0; i < _strings.Length; i++)
            {
                var segs = _strings[i];
                if (!show) { foreach (var sgm in segs) sgm.gameObject.SetActive(false); continue; }
                Vector2 a = _stringLayer.InverseTransformPoint(_dots[StringTips[i]].position);
                Vector2 b = _stringLayer.InverseTransformPoint(_player.TransformPoint(StringAnchors[i]));
                float len = Vector2.Distance(a, b);
                float slack = _slipping ? 0.28f : 0.12f;
                float sag = len * slack * (1f - pull) + Mathf.Sin(Time.unscaledTime * 2.6f + i) * 6f * (1f - pull);
                Vector2 ctrl = (a + b) * 0.5f + Vector2.down * sag + Vector2.right * Mathf.Sin(Time.unscaledTime * 1.7f + i * 1.3f) * 10f * (1f - pull);
                Vector2 prev = a;
                for (int k = 0; k < segs.Length; k++)
                {
                    float t = (k + 1f) / segs.Length;
                    Vector2 p = (1 - t) * (1 - t) * a + 2 * (1 - t) * t * ctrl + t * t * b; // quadratic bezier
                    Vector2 d = p - prev;
                    var sgm = segs[k];
                    sgm.gameObject.SetActive(true);
                    sgm.anchoredPosition = prev;
                    sgm.sizeDelta = new Vector2(d.magnitude + 1f, 2.5f + pull * 1.5f);
                    sgm.localRotation = Quaternion.Euler(0, 0, Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg);
                    prev = p;
                }
            }
        }

        // =================================================================== simulation
        void Step(float dt)
        {
            _time += dt;
            _speed = StartSpeed + (MaxSpeed - StartSpeed) * (1f - Mathf.Exp(-_time / 100f));
            float dx = _speed * dt;
            _distance += dx;
            ScrollLayers(dx);

            // player physics
            if (Puppet) StepPuppet(dt);
            else
            {
                _px = Mathf.Lerp(_px, PlayerX, 1f - Mathf.Exp(-dt * 4f));
                _stamina = Mathf.Min(1f, _stamina + StaminaRecharge * dt);
                if (_grounded && _time - _jumpRequest <= JumpBuffer)
                {
                    _pvy = JumpV; _grounded = false; _jumpRequest = -10f;
                    Sfx("jump"); Dust(_px - 20, GroundY, 6);
                }
                if (!_grounded)
                {
                    _pvy -= Gravity * dt;
                    _py += _pvy * dt;
                    if (_py <= 0) { _py = 0; _pvy = 0; _grounded = true; Dust(_px, GroundY, 8); }
                }
            }
            _staminaGo.SetActive(Puppet);
            _staminaFill.sizeDelta = new Vector2(262f * _stamina, 18f);
            _staminaFillImg.color = _slipping ? new Color(1f, 0.35f, 0.3f) : (_stamina < 0.3f ? new Color(1f, 0.55f, 0.3f) : new Color(1f, 0.8f, 0.35f));
            _invuln = Mathf.Max(0, _invuln - dt);
            _throwAnim = Mathf.Max(0, _throwAnim - dt);
            _hurtAnim = Mathf.Max(0, _hurtAnim - dt);
            AnimatePlayer(dt);

            // spawning
            if (_distance >= _nextSpawn) SpawnPattern();

            // entities
            float pL = _px - 36, pR = _px + 36, pB = GroundY + _py + 10, pT = GroundY + _py + 175;
            for (int i = _ents.Count - 1; i >= 0; i--)
            {
                var e = _ents[i];
                e.t += dt;
                if (e.kind == Kind.Axe)
                {
                    e.x += AxeSpeed * dt;
                    e.rt.localRotation = Quaternion.Euler(0, 0, -e.t * 900f);
                    if (e.x > W + 120 || e.dead) { Kill(i); continue; }
                    for (int j = 0; j < _ents.Count; j++)
                    {
                        var o = _ents[j];
                        if (!o.Enemy || o.dead) continue;
                        if (Overlap(e.x - 34, e.x + 34, e.y - 34, e.y + 34, o.x - o.w * 0.5f, o.x + o.w * 0.5f, o.y, o.y + o.h))
                        {
                            Defeat(o); e.dead = true; break;
                        }
                    }
                    e.rt.anchoredPosition = new Vector2(e.x, e.y);
                    continue;
                }

                e.x -= (dx + e.vx * dt);
                if (e.dead)
                {
                    e.dieT += dt;
                    e.vy -= Gravity * 0.6f * dt;
                    e.y += e.vy * dt;
                    e.rt.localRotation = Quaternion.Euler(0, 0, e.dieT * 360f);
                    e.img.color = new Color(1, 1, 1, Mathf.Clamp01(1.2f - e.dieT));
                    e.rt.anchoredPosition = new Vector2(e.x, e.y);
                    if (e.dieT > 1.2f || e.y < -300) Kill(i);
                    continue;
                }
                if (e.x < -250) { Kill(i); continue; }

                // per-kind motion + animation
                switch (e.kind)
                {
                    case Kind.Bee: case Kind.Fly: e.y = e.baseY + Mathf.Sin(e.t * 5f) * 22f; break;
                    case Kind.Saw: e.rt.localRotation = Quaternion.Euler(0, 0, e.t * 540f); break;
                    case Kind.Coin:
                        e.rt.localScale = new Vector3(Mathf.Abs(Mathf.Cos(e.t * 5f)) * 0.8f + 0.2f, 1, 1);
                        break;
                    case Kind.AxePickup: case Kind.Heart:
                        e.y = e.baseY + Mathf.Sin(e.t * 3f) * 14f;
                        if (e.kind == Kind.AxePickup) e.rt.localRotation = Quaternion.Euler(0, 0, Mathf.Sin(e.t * 2.5f) * 20f);
                        break;
                }
                if (e.frames != null && e.frames.Length > 0) e.img.sprite = e.frames[(int)(e.t * e.fps) % e.frames.Length];
                e.rt.anchoredPosition = new Vector2(e.x, e.y);
                if (e.glow != null) e.glow.anchoredPosition = new Vector2(e.x, e.y + e.dispH * 0.5f);

                // collisions with the player
                float hw = e.w * 0.5f;
                float eb = e.centered ? e.y - e.h * 0.5f : e.y;
                if (!Overlap(pL, pR, pB, pT, e.x - hw, e.x + hw, eb, eb + e.h)) continue;
                if (e.Pickup) { Collect(e); Kill(i); continue; }
                bool stompable = e.kind == Kind.Zombie || e.kind == Kind.SlimeFire;
                if (stompable && _pvy < 0 && pB > e.y + e.h * 0.55f)
                {
                    Defeat(e);
                    _pvy = JumpV * 0.7f; _grounded = false;
                    Flash("GIẪM BẸP!");
                    continue;
                }
                if (_invuln <= 0) Hurt();
            }

            UpdateParticles(dt);
            UpdateHud();
            if (_hintT > 0)
            {
                _hintT -= dt;
                _hintTxt.text = !Puppet ? "Space = nhảy   •   F = ném rìu" : "Nâng tay = NHẤC NHÂN VẬT   •   Trái/phải = LÙI/TIẾN   •   Nắm tay = NÉM RÌU";
                _hintTxt.color = new Color(1, 1, 1, Mathf.Clamp01(_hintT));
            }
        }

        static bool Overlap(float l1, float r1, float b1, float t1, float l2, float r2, float b2, float t2)
            => l1 < r2 && r1 > l2 && b1 < t2 && t1 > b2;

        void ScrollLayers(float dx)
        {
            Scroll(_clouds, dx * 0.03f);
            Scroll(_far, dx * 0.12f);
            Scroll(_mid, dx * 0.3f);
            Scroll(_near, dx * 0.6f);
            Scroll(_ground, dx);
        }

        void Scroll(RawImage ri, float dx)
        {
            if (ri == null || ri.texture == null) return;
            var rt = ri.rectTransform;
            float tileW = ri.texture.width * (rt.rect.height / ri.texture.height); // keep texel aspect
            var uv = ri.uvRect;
            uv.width = W / Mathf.Max(1f, tileW);
            uv.x = Mathf.Repeat(uv.x + dx / Mathf.Max(1f, tileW), 1f);
            ri.uvRect = uv;
        }

        void AnimatePlayerIdle(float dt)
        {
            _runAnim += dt;
            _playerImg.sprite = _phase == Phase.Intro ? _heroRun[(int)(_runAnim * 10f) % _heroRun.Length] : S("gr_hero_idle");
            _player.anchoredPosition = new Vector2(PlayerX, GroundY - 8);
            _playerShadow.localScale = Vector3.one;
        }

        void AnimatePlayer(float dt)
        {
            _runAnim += dt * (_speed / StartSpeed);
            Sprite s;
            if (_hurtAnim > 0) s = S("gr_hero_hurt");
            else if (_throwAnim > 0) s = _throwAnim > 0.12f ? S("gr_hero_attack1") : S("gr_hero_attack2");
            else if (!_grounded) s = _pvy > -80f ? S("gr_hero_jump") : S("gr_hero_fall"); // arms up while hanging on the strings
            else s = _heroRun[(int)(_runAnim * 11f) % _heroRun.Length];
            _playerImg.sprite = s;
            _player.anchoredPosition = new Vector2(_px, GroundY + _py - 8);
            _playerShadow.anchoredPosition = new Vector2(_px, GroundY + 6);
            // puppet lean: the hero tilts toward where the hand is
            float targetLean = _tracker.HandVisible ? -(_gestures.PalmCentre.x - 0.5f) * 24f : 0f;
            _lean = Mathf.Lerp(_lean, targetLean, 1f - Mathf.Exp(-dt * 8f));
            _player.localRotation = Quaternion.Euler(0, 0, _lean);
            float k = Mathf.Clamp01(1f - _py / 500f);
            _playerShadow.localScale = new Vector3(0.5f + 0.5f * k, 0.5f + 0.5f * k, 1);
            _playerImg.color = _invuln > 0 && Mathf.Repeat(_invuln, 0.16f) < 0.08f ? new Color(1, 1, 1, 0.35f) : Color.white;
        }

        void TryThrow()
        {
            if (_axes <= 0) { Sfx("bump"); Flash("HẾT RÌU!"); return; }
            _axes--;
            _throwAnim = 0.25f;
            var e = NewEnt(Kind.Axe, "gr_axe", _px + 60, GroundY + _py + 130, 80, 80, 0);
            e.rt.pivot = new Vector2(0.5f, 0.5f);
            Sfx("throw");
        }

        void Collect(Ent e)
        {
            switch (e.kind)
            {
                case Kind.Coin: _coins++; Sfx("coin", 0.55f); Burst(e.x, e.y + 30, new Color(1f, 0.85f, 0.3f), 6, 240f); break;
                case Kind.AxePickup:
                    _axes = Mathf.Min(MaxAxes, _axes + 3); Sfx("magic"); Flash("+3 RÌU");
                    Burst(e.x, e.y + 40, new Color(0.85f, 0.9f, 1f), 12, 320f);
                    break;
                case Kind.Heart:
                    _lives = Mathf.Min(MaxLives, _lives + 1); Sfx("gem"); Flash("+1 MẠNG");
                    Burst(e.x, e.y + 35, new Color(1f, 0.4f, 0.45f), 12, 320f);
                    break;
            }
        }

        void Defeat(Ent e)
        {
            e.dead = true;
            e.vy = 900f; e.vx = -250f;
            _kills++;
            if (e.kind == Kind.Zombie) e.img.sprite = S("gr_zombie_hurt");
            else if (e.kind == Kind.SlimeFire) e.img.sprite = S("gr_e_slime_fire_flat");
            else if (e.kind == Kind.SlimeSpike) e.img.sprite = S("gr_e_slime_spike_flat");
            e.frames = null;
            Sfx("disappear");
            Burst(e.x, e.y + e.h * 0.5f, new Color(1f, 0.95f, 0.6f), 14, 420f, true);
            _shake = Mathf.Max(_shake, 0.25f);
        }

        void Hurt()
        {
            _lives--;
            _invuln = Invulnerable;
            _hurtAnim = 0.45f;
            _shake = 1f;
            Sfx("hurt");
            Burst(_px, GroundY + _py + 100, new Color(1f, 0.35f, 0.35f), 12, 380f);
            if (_lives <= 0) { _playerImg.sprite = S("gr_hero_hurt"); GameOver(); }
        }

        void Flash(string s) { _flashTxt.text = s; _flashT = 0.9f; }
        void GestureFlash(string s) { if (!_keyboardMode) { _gestureTxt.text = "<color=#ffe27a>" + s + "</color>"; } }

        void UpdateHud()
        {
            for (int i = 0; i < MaxLives; i++) _hearts[i].sprite = S(i < _lives ? "gr_t_hud_heart" : "gr_t_hud_heart_empty");
            _coinTxt.text = _coins.ToString();
            _axeTxt.text = "x" + _axes;
            _axeTxt.color = _axes == 0 ? new Color(1f, 0.5f, 0.45f) : Color.white;
            _distTxt.text = Mathf.FloorToInt(_distance / 100f) + " m";
        }

        // =================================================================== spawning
        float Rand(float a, float b) => a + (float)_rng.NextDouble() * (b - a);
        float AirTime => 2f * JumpV / Gravity;
        float JumpLen => AirTime * _speed;

        Ent NewEnt(Kind k, string sprite, float x, float y, float w, float h, float vx, Sprite[] frames = null, float fps = 0, float displayScale = 1f, bool glow = false)
        {
            var e = new Ent { kind = k, x = x, y = y, baseY = y, w = w, h = h, vx = vx, frames = frames, fps = fps, dispH = h * displayScale };
            if (glow)
            {
                var gi = Img("Glow", _entLayer, S("gr_glow"), new Color(1f, 0.9f, 0.55f, 0.55f));
                e.glow = Place(gi.rectTransform, Vector2.zero, new Vector2(0.5f, 0.5f), new Vector2(x, y + e.dispH * 0.5f), new Vector2(170, 170));
            }
            e.img = Img(k.ToString(), _entLayer, frames != null ? frames[0] : S(sprite));
            e.img.preserveAspect = true;
            var sp = e.img.sprite;
            float aspect = sp != null ? sp.rect.width / sp.rect.height : 1f;
            e.rt = Place(e.img.rectTransform, Vector2.zero, new Vector2(0.5f, 0f), new Vector2(x, y), new Vector2(e.dispH * aspect, e.dispH));
            _ents.Add(e);
            return e;
        }

        void Kill(int i)
        {
            var e = _ents[i];
            if (e.rt != null) Destroy(e.rt.gameObject);
            if (e.glow != null) Destroy(e.glow.gameObject);
            _ents.RemoveAt(i);
        }

        void SpawnPattern()
        {
            float x = W + 160;
            float gy = GroundY - 4;
            float diff = Mathf.Clamp01(_time / 90f);           // 0 → 1 over 1.5 minutes
            int pendingAxes = 0;
            foreach (var e in _ents) if (e.kind == Kind.AxePickup) pendingAxes += 3;
            float gapMin = JumpLen + 260f;
            float gap;

            if (_axes + pendingAxes <= 1)
            {
                SpawnAxePickup(x, _rng.NextDouble() < 0.5);
                gap = Rand(500, 750);
            }
            else if (_lives < MaxLives && _rng.NextDouble() < 0.06)
            {
                NewEnt(Kind.Heart, "gr_t_heart", x, GroundY + Rand(60, 260), 70, 70, 0, null, 0, 1.2f, true);
                gap = Rand(400, 600);
            }
            else
            {
                double r = _rng.NextDouble();
                double wHaz = 0.32, wZom = 0.22, wSlime = 0.12 + 0.08 * diff, wFly = _time > 12f ? 0.12 + 0.1 * diff : 0, wCoins = 0.16, wAxe = 0.08;
                double sum = wHaz + wZom + wSlime + wFly + wCoins + wAxe;
                r *= sum;
                if ((r -= wHaz) < 0)
                {
                    float roll = (float)_rng.NextDouble();
                    if (roll < 0.45f) { NewEnt(Kind.Spikes, "gr_t_spikes", x, gy, 72, 48, 0, null, 0, 2.2f); if (diff > 0.4f && _rng.NextDouble() < 0.4) NewEnt(Kind.Spikes, "gr_t_spikes", x + 70, gy, 72, 48, 0, null, 0, 2.2f); }
                    else if (roll < 0.75f)
                    {
                        var saw = NewEnt(Kind.Saw, "gr_t_saw", x, gy + 52, 84, 84, 0, null, 0, 1.45f);
                        saw.centered = true;
                        saw.rt.pivot = new Vector2(0.5f, 0.5f);
                    }
                    else NewEnt(Kind.Fence, "gr_t_fence", x, gy, 84, 92, 0, null, 0, 1.4f);
                    SpawnCoinArc(x);
                    gap = gapMin + Rand(80, 520) * (1.2f - diff * 0.5f);
                }
                else if ((r -= wZom) < 0)
                {
                    var z = NewEnt(Kind.Zombie, null, x, gy - 6, 72, 175, Rand(80, 160) + 60 * diff, _zombieWalk, 10f, 1.38f);
                    z.rt.localScale = new Vector3(-1, 1, 1);
                    gap = gapMin + Rand(150, 500);
                }
                else if ((r -= wSlime) < 0)
                {
                    bool spike = _rng.NextDouble() < 0.5;
                    NewEnt(spike ? Kind.SlimeSpike : Kind.SlimeFire, null, x, gy, 78, 70, Rand(40, 120), spike ? _slimeSpike : _slimeFire, 6f, 1.6f);
                    gap = gapMin + Rand(100, 450);
                }
                else if ((r -= wFly) < 0)
                {
                    bool bee = _rng.NextDouble() < 0.5;
                    // head height: standing player is hit, so it must be shot down (or timed under a jump arc)
                    NewEnt(bee ? Kind.Bee : Kind.Fly, null, x, GroundY + (_rng.NextDouble() < 0.5 ? Rand(120, 175) : Rand(260, 380)), 80, 70, Rand(120, 220), bee ? _beeFly : _flyFly, 12f, 1.45f);
                    gap = gapMin * 0.8f + Rand(200, 500);
                }
                else if ((r -= wCoins) < 0)
                {
                    int n = 6 + _rng.Next(4);
                    bool high = _rng.NextDouble() < 0.35;
                    for (int i = 0; i < n; i++) NewEnt(Kind.Coin, "gr_t_coin_gold", x + i * 80, GroundY + (high ? 250 : 40), 56, 56, 0, null, 0, 1.15f);
                    gap = n * 80 + Rand(250, 450);
                }
                else
                {
                    SpawnAxePickup(x, _rng.NextDouble() < 0.6);
                    gap = Rand(450, 700);
                }
            }
            _nextSpawn = _distance + Mathf.Max(gap, 380f);
        }

        void SpawnAxePickup(float x, bool high)
        {
            NewEnt(Kind.AxePickup, "gr_axe", x, GroundY + (high ? 240 : 50), 80, 80, 0, null, 0, 1.15f, true);
        }

        /// Coins along the hero's jump arc, centred on a hazard — rewards a well-timed jump.
        void SpawnCoinArc(float hazardX)
        {
            float air = AirTime;
            for (int i = 0; i < 5; i++)
            {
                float tau = air * (i + 0.5f) / 5f;
                float cx = hazardX - _speed * air * 0.5f + _speed * tau;
                float cy = GroundY + 40 + JumpV * tau - 0.5f * Gravity * tau * tau;
                NewEnt(Kind.Coin, "gr_t_coin_gold", cx, cy, 56, 56, 0, null, 0, 1.15f);
            }
        }

        // =================================================================== particles
        Image TakePart()
        {
            Image im;
            if (_partPool.Count > 0) { im = _partPool.Pop(); im.gameObject.SetActive(true); }
            else
            {
                im = Img("P", _fxLayer, S("gr_dot"));
                im.rectTransform.anchorMin = im.rectTransform.anchorMax = Vector2.zero;
            }
            return im;
        }

        void Recycle(Image im)
        {
            if (im == null) return;
            im.gameObject.SetActive(false);
            _partPool.Push(im);
        }

        void Burst(float x, float y, Color c, int n, float speed, bool stars = false)
        {
            for (int i = 0; i < n; i++)
            {
                var im = TakePart();
                im.sprite = stars && i % 2 == 0 ? S("gr_t_star") : S("gr_dot");
                float a = Rand(0, Mathf.PI * 2);
                float sp = Rand(0.4f, 1f) * speed;
                _parts.Add(new Particle
                {
                    rt = im.rectTransform, img = im, p = new Vector2(x, y), v = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * sp,
                    life = Rand(0.4f, 0.8f), max = 0.8f, size = Rand(14, 30) * (stars ? 1.6f : 1f), c = c, grav = 600f, spin = Rand(-400, 400)
                });
            }
        }

        void Dust(float x, float y, int n)
        {
            for (int i = 0; i < n; i++)
            {
                var im = TakePart();
                im.sprite = S("gr_dot");
                _parts.Add(new Particle
                {
                    rt = im.rectTransform, img = im, p = new Vector2(x + Rand(-30, 30), y + Rand(0, 10)),
                    v = new Vector2(Rand(-260, -60), Rand(30, 140)), life = Rand(0.3f, 0.55f), max = 0.55f,
                    size = Rand(14, 26), c = new Color(0.95f, 0.8f, 0.7f, 0.7f), grav = -40f
                });
            }
        }

        void UpdateParticles(float dt)
        {
            for (int i = _parts.Count - 1; i >= 0; i--)
            {
                var p = _parts[i];
                p.life -= dt;
                if (p.life <= 0) { Recycle(p.img); _parts.RemoveAt(i); continue; }
                p.v.y -= p.grav * dt;
                p.p += p.v * dt;
                float k = p.life / p.max;
                p.rt.anchoredPosition = p.p;
                p.rt.sizeDelta = Vector2.one * p.size * (0.4f + 0.6f * k);
                p.rt.localRotation = Quaternion.Euler(0, 0, p.spin * p.life);
                var c = p.c; c.a *= Mathf.Clamp01(k * 1.5f);
                p.img.color = c;
                _parts[i] = p;
            }
        }
    }
}

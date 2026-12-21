// WorldSessions (2026-12-20, user): one small, mostly transparent box in a chart corner naming the trading-session
// phase we are in (NY Morning / NY Lunch / NY Afternoon, Europe ..., Asia ...), the time in ET and PT, and the next phase.
// Exchange clocks: Tokyo, Hong Kong, Shanghai, London, New York local time + open / lunch / closed.
// Context rows (from GFX2): price vs the Globex VWAP (18:00 ET reset), vs the EMA, and the 09:30:00-09:30:30 ET opening-range trend.
// Same names and rules as analysis/research/scripts/market_sessions.py (the single source; keep the two in step).
// Each region's rule is in its exchange's own time zone, so the DST weeks (US / UK / Japan) come out right.
// Clock = NinjaTrader's (Core.Globals.Now), so Playback shows the replay time. Draws nothing on the price scale.
#region Using declarations
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Serialization;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.NinjaScript;
#endregion

namespace NinjaTrader.NinjaScript.Indicators
{
	public class WorldSessions : Indicator
	{
		public enum BoxCorner { TopRight, TopLeft, BottomRight, BottomLeft }

		private static readonly TimeZoneInfo TzNy = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
		private static readonly TimeZoneInfo TzLdn = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
		private static readonly TimeZoneInfo TzTky = TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time");
		private static readonly TimeZoneInfo TzPt = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
		private static readonly TimeZoneInfo TzHk = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");   // UTC+8, no DST: Hong Kong + Shanghai

		// zone, start, end (minutes after local midnight, end exclusive), name -- checked in order, NY first
		private struct Rule { public int Zone; public int A; public int B; public string Name; }
		private static readonly Rule[] Rules =
		{
			R(0, 9, 30, 12, 0, "NY Morning"), R(0, 12, 0, 13, 30, "NY Lunch"), R(0, 13, 30, 16, 0, "NY Afternoon"),
			R(0, 16, 0, 17, 0, "NY After Hours"), R(0, 17, 0, 18, 0, "CME Break"),
			R(1, 8, 0, 12, 0, "Europe Morning"), R(1, 12, 0, 13, 0, "Europe Lunch"), R(1, 13, 0, 24, 0, "Europe Afternoon / NY Pre-Market"),
			// 12-21 (user): lunch = Tokyo's break (11:30 JST) until Hong Kong + Shanghai reopen (13:00 local = 14:00 JST);
			// afternoon = until Hong Kong closes (16:00 HKT = 03:00 ET in winter, the London open)
			R(2, 9, 0, 11, 30, "Asia Morning"), R(2, 11, 30, 14, 0, "Asia Lunch"), R(3, 13, 0, 16, 0, "Asia Afternoon"),
		};
		private static TimeZoneInfo Zone(int z) { return z == 0 ? TzNy : z == 1 ? TzLdn : z == 2 ? TzTky : TzHk; }

		// exchange clocks: name, zone, regular sessions in local minutes (two = lunch between); holidays not handled
		private struct Exch { public string Name; public int Zone; public int[] S; }
		private static readonly Exch[] Exchanges =
		{
			new Exch { Name = "Tokyo", Zone = 2, S = new[] { 540, 690, 750, 930 } },        // 09:00-11:30, 12:30-15:30
			new Exch { Name = "Hong Kong", Zone = 3, S = new[] { 570, 720, 780, 960 } },    // 09:30-12:00, 13:00-16:00
			new Exch { Name = "Shanghai", Zone = 3, S = new[] { 570, 690, 780, 900 } },     // 09:30-11:30, 13:00-15:00
			new Exch { Name = "London", Zone = 1, S = new[] { 480, 990 } },                 // 08:00-16:30
			new Exch { Name = "New York", Zone = 0, S = new[] { 570, 960 } },               // 09:30-16:00 (pre-market from 04:00)
		};

		/// <summary>Local time + status ("open", "lunch", "pre-market", "closed") of each exchange (same as market_sessions.exchange_status).</summary>
		public static System.Collections.Generic.List<Tuple<string, string, string>> ExchangeStatus(DateTime utc)
		{
			var o = new System.Collections.Generic.List<Tuple<string, string, string>>();
			foreach (Exch x in Exchanges)
			{
				DateTime lt = TimeZoneInfo.ConvertTimeFromUtc(utc, Zone(x.Zone));
				int m = lt.Hour * 60 + lt.Minute;
				string st = "closed";
				if (lt.DayOfWeek != DayOfWeek.Saturday && lt.DayOfWeek != DayOfWeek.Sunday)
				{
					if ((m >= x.S[0] && m < x.S[1]) || (x.S.Length > 2 && m >= x.S[2] && m < x.S[3])) st = "open";
					else if (x.S.Length > 2 && m >= x.S[1] && m < x.S[2]) st = "lunch";
					else if (x.Zone == 0 && m >= 240 && m < 570) st = "pre-market";
				}
				o.Add(Tuple.Create(x.Name, lt.ToString("HH:mm"), st));
			}
			return o;
		}
		private static Rule R(int z, int ah, int am, int bh, int bm, string n) { return new Rule { Zone = z, A = ah * 60 + am, B = bh * 60 + bm, Name = n }; }

		private DispatcherTimer timer;
		private int cacheMinute = -1;
		private string cacheNow = "", cacheNext = "";
		private DateTime cacheUtc;

		// context rows (2026-12-20, user: what GFX2 shows) -- Globex VWAP, EMA, opening-range trend
		private EMA ema;
		private double vCumPV, vCumV, vBarPV, vBarV;
		private DateTime vSession = DateTime.MinValue;
		private double ctxClose, ctxVwap, ctxEma, orH, orL, orHToday, orLToday;
		private bool ctxReady;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "Small corner box: the trading-session phase now (NY / Europe / Asia), ET + PT time and the next phase.";
				Name = "WorldSessions";
				Calculate = Calculate.OnPriceChange;
				IsOverlay = true;
				DisplayInDataBox = false;
				DrawOnPricePanel = true;
				PaintPriceMarkers = false;
				IsSuspendedWhileInactive = true;
				Corner = BoxCorner.TopRight;
				BoxOpacity = 35;
				FontSize = 12;
				ShowNext = true;
				OffsetY = 30;
				ShowContext = true;
				EmaPeriod = 50;
				OrStartEt = 93000;
				OrEndEt = 93030;
				ShowClocks = true;
			}
			else if (State == State.Configure)
			{
				if (ShowContext) AddDataSeries(BarsPeriodType.Second, 30);   // opening range, like GFX2
			}
			else if (State == State.DataLoaded)
			{
				if (ShowContext) ema = EMA(Closes[0], EmaPeriod);
			}
			else if (State == State.Historical)
			{
				if (ChartControl != null)
					ChartControl.Dispatcher.InvokeAsync(() =>
					{
						timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };   // repaint when no ticks come in
						timer.Tick += (s, e) => { if (ChartControl != null) ChartControl.InvalidateVisual(); };
						timer.Start();
					});
			}
			else if (State == State.Terminated)
			{
				if (timer != null && ChartControl != null)
					ChartControl.Dispatcher.InvokeAsync(() => { if (timer != null) { timer.Stop(); timer = null; } });
			}
		}

		private static DateTime ToEt(DateTime chartTime)
		{
			return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(chartTime, DateTimeKind.Unspecified), NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo, TzNy);
		}

		protected override void OnBarUpdate()
		{
			if (!ShowContext) return;
			if (BarsInProgress == 1)
			{
				// GFX2's opening range, in ET: the 30-s bar(s) ending inside (OrStartEt, OrEndEt]; kept until the next open
				if (CurrentBars[1] < 1) return;
				int t0 = ToTime(ToEt(Times[1][0])), t1 = ToTime(ToEt(Times[1][1]));
				bool in0 = t0 > OrStartEt && t0 <= OrEndEt, in1 = t1 > OrStartEt && t1 <= OrEndEt;
				if (in0)
				{
					if (!in1) { orHToday = Highs[1][0]; orLToday = Lows[1][0]; }
					else { orHToday = Math.Max(orHToday, Highs[1][0]); orLToday = Math.Min(orLToday, Lows[1][0]); }
				}
				else if (in1) { orH = orHToday; orL = orLToday; }
				return;
			}
			if (BarsInProgress != 0 || CurrentBars[0] < 1) return;
			// Globex VWAP: resets at the 18:00 ET reopen (GFX2 reset at the chart's midnight = 03:00 ET here)
			DateTime et = ToEt(Time[0]);
			DateTime sess = et.Hour >= 18 ? et.Date.AddDays(1) : et.Date;
			if (IsFirstTickOfBar)
			{
				vCumPV += vBarPV; vCumV += vBarV; vBarPV = 0; vBarV = 0;   // commit the bar that just closed
				if (sess != vSession) { vCumPV = 0; vCumV = 0; vSession = sess; }
			}
			vBarPV = (High[0] + Low[0] + Close[0]) / 3.0 * Volume[0];
			vBarV = Volume[0];
			ctxVwap = vCumV + vBarV > 0 ? (vCumPV + vBarPV) / (vCumV + vBarV) : 0;
			ctxEma = CurrentBars[0] >= EmaPeriod ? ema[0] : 0;
			ctxClose = Close[0];
			ctxReady = true;
		}

		/// <summary>Session phase at a UTC moment (same rules as market_sessions.phase).</summary>
		public static string PhaseAt(DateTime utc)
		{
			DateTime et = TimeZoneInfo.ConvertTimeFromUtc(utc, TzNy);
			int h = et.Hour * 60 + et.Minute;
			DayOfWeek wd = et.DayOfWeek;
			if (wd == DayOfWeek.Saturday || (wd == DayOfWeek.Sunday && h < 18 * 60) || (wd == DayOfWeek.Friday && h >= 17 * 60))
				return "Weekend";
			foreach (Rule r in Rules)
			{
				DateTime lt = TimeZoneInfo.ConvertTimeFromUtc(utc, Zone(r.Zone));
				int m = lt.Hour * 60 + lt.Minute;
				if (m >= r.A && m < r.B)
				{
					if (r.Zone == 1 && r.A == 13 * 60 && h >= 9 * 60 + 30) continue;   // Europe Afternoon only until the NY open
					return r.Name;
				}
			}
			DateTime hk = TimeZoneInfo.ConvertTimeFromUtc(utc, TzHk);
			return hk.Hour >= 16 ? "Pre-London" : "Globex Open";   // Hong Kong closed, London not open / before Tokyo opens
		}

		/// <summary>The phase now (NinjaTrader clock), for strategies / loggers.</summary>
		[Browsable(false), XmlIgnore]
		public string SessionName { get { return PhaseAt(NowUtc()); } }

		private static DateTime NowUtc()
		{
			DateTime now = NinjaTrader.Core.Globals.Now;   // NinjaTrader's time zone (replay time under Playback)
			return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(now, DateTimeKind.Unspecified), NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo);
		}

		private void Refresh(DateTime utc)
		{
			int minute = (int)(utc.Ticks / TimeSpan.TicksPerMinute);
			if (minute == cacheMinute) return;
			cacheMinute = minute; cacheUtc = utc;
			cacheNow = PhaseAt(utc);
			cacheNext = "";
			DateTime start = new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, DateTimeKind.Utc);
			for (int i = 1; i <= 3 * 24 * 60; i++)   // first minute with another phase, up to 3 days (weekend)
			{
				string p = PhaseAt(start.AddMinutes(i));
				if (p != cacheNow)
				{
					TimeSpan d = start.AddMinutes(i) - utc;
					int hh = (int)d.TotalHours, mm = (int)Math.Ceiling(d.TotalMinutes - hh * 60);
					if (mm == 60) { hh++; mm = 0; }
					cacheNext = p + " in " + (hh > 0 ? hh + "h" + mm.ToString("00") + "m" : mm + "m");
					break;
				}
			}
		}

		private static System.Windows.Media.Color Accent(string p)
		{
			if (p.StartsWith("NY")) return System.Windows.Media.Color.FromRgb(240, 160, 60);
			if (p.StartsWith("Europe")) return System.Windows.Media.Color.FromRgb(90, 150, 240);
			if (p.StartsWith("Asia")) return System.Windows.Media.Color.FromRgb(60, 200, 170);
			return System.Windows.Media.Color.FromRgb(150, 150, 150);
		}

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);
			if (RenderTarget == null || ChartPanel == null) return;
			DateTime utc = NowUtc();
			Refresh(utc);
			DateTime et = TimeZoneInfo.ConvertTimeFromUtc(utc, TzNy), pt = TimeZoneInfo.ConvertTimeFromUtc(utc, TzPt);
			string l1 = cacheNow, l2 = et.ToString("HH:mm") + " ET · " + pt.ToString("HH:mm") + " PT", l3 = ShowNext ? cacheNext : "";
			// rows: text + colour (0 green, 1 red, 2 white, 3 grey, 4 amber, 5 dim, -1 = separator line)
			var rows = new System.Collections.Generic.List<Tuple<string, int>>();
			if (ShowClocks)
			{
				rows.Add(Tuple.Create(" ", -1));
				foreach (var c in ExchangeStatus(utc))
					rows.Add(Tuple.Create(c.Item1.PadRight(10) + c.Item2 + "  " + c.Item3,
						c.Item3 == "open" ? 0 : c.Item3 == "lunch" ? 4 : c.Item3 == "pre-market" ? 5 : 3));
			}
			if (ShowContext && ctxReady)
			{
				rows.Add(Tuple.Create(" ", -1));
				double c = ctxClose;
				bool aV = ctxVwap > 0 && c > ctxVwap, aE = ctxEma > 0 && c > ctxEma;
				if (ctxVwap > 0) rows.Add(Tuple.Create("VWAP     " + (aV ? "\u25B2 Above  " : "\u25BC Below  ") + (c - ctxVwap).ToString("+0;-0"), aV ? 0 : 1));
				if (ctxEma > 0) rows.Add(Tuple.Create("EMA " + EmaPeriod + "   " + (aE ? "\u25B2 Above  " : "\u25BC Below  ") + (c - ctxEma).ToString("+0;-0"), aE ? 0 : 1));
				string tr; int tc;
				if (orH <= 0 || orL <= 0) { tr = "NEUTRAL (no OR yet)"; tc = 3; }
				else if (c > orH) { tr = "BULLISH"; tc = aE && aV ? 0 : 2; }
				else if (c < orL) { tr = "BEARISH"; tc = !aE && !aV ? 1 : 2; }
				else { tr = "NEUTRAL (inside OR)"; tc = 3; }
				rows.Add(Tuple.Create("Trend    " + tr, tc));
			}

			var fac = NinjaTrader.Core.Globals.DirectWriteFactory;
			using (var fBig = new SharpDX.DirectWrite.TextFormat(fac, "Segoe UI", SharpDX.DirectWrite.FontWeight.SemiBold, SharpDX.DirectWrite.FontStyle.Normal, FontSize + 1))
			using (var fSmall = new SharpDX.DirectWrite.TextFormat(fac, "Segoe UI", FontSize - 2))
			using (var t1 = new SharpDX.DirectWrite.TextLayout(fac, l1, fBig, 600, 50))
			using (var t2 = new SharpDX.DirectWrite.TextLayout(fac, l2, fSmall, 600, 50))
			using (var t3 = new SharpDX.DirectWrite.TextLayout(fac, l3, fSmall, 600, 50))
			using (var fRow = new SharpDX.DirectWrite.TextFormat(fac, "Consolas", FontSize - 2))
			{
				var rl = new System.Collections.Generic.List<SharpDX.DirectWrite.TextLayout>();
				foreach (var r in rows) rl.Add(new SharpDX.DirectWrite.TextLayout(fac, r.Item1, fRow, 600, 50));
				float pad = 8, gap = 2, accentW = 3, sep = 7;
				float tw = Math.Max(t1.Metrics.Width, Math.Max(t2.Metrics.Width, l3.Length > 0 ? t3.Metrics.Width : 0));
				float rh = 0;
				for (int i = 0; i < rl.Count; i++) { if (rows[i].Item2 < 0) { rh += sep; continue; } tw = Math.Max(tw, rl[i].Metrics.Width); rh += rl[i].Metrics.Height + gap; }
				float w = tw + pad * 2 + accentW + 4;
				float h = t1.Metrics.Height + gap + t2.Metrics.Height + (l3.Length > 0 ? gap + t3.Metrics.Height : 0) + rh + pad * 2;
				float margin = 10;
				bool right = Corner == BoxCorner.TopRight || Corner == BoxCorner.BottomRight, top = Corner == BoxCorner.TopRight || Corner == BoxCorner.TopLeft;
				float x = right ? ChartPanel.X + ChartPanel.W - w - margin : ChartPanel.X + margin;
				float y = top ? ChartPanel.Y + OffsetY : ChartPanel.Y + ChartPanel.H - h - OffsetY;

				var acc = Accent(l1);
				var aa = RenderTarget.AntialiasMode;
				RenderTarget.AntialiasMode = SharpDX.Direct2D1.AntialiasMode.PerPrimitive;
				using (var bg = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.08f, 0.09f, 0.11f, BoxOpacity / 100f)))
				using (var edge = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(1f, 1f, 1f, 0.08f)))
				using (var bar = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(acc.R / 255f, acc.G / 255f, acc.B / 255f, 0.85f)))
				using (var main = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.93f, 0.94f, 0.96f, 0.92f)))
				using (var dim = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.80f, 0.82f, 0.86f, 0.70f)))
				using (var up = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.35f, 0.85f, 0.45f, 0.95f)))
				using (var dn = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.95f, 0.38f, 0.38f, 0.95f)))
				using (var grey = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.60f, 0.62f, 0.66f, 0.85f)))
				using (var amber = new SharpDX.Direct2D1.SolidColorBrush(RenderTarget, new SharpDX.Color4(0.95f, 0.75f, 0.30f, 0.95f)))
				{
					var rr = new SharpDX.Direct2D1.RoundedRectangle { Rect = new SharpDX.RectangleF(x, y, w, h), RadiusX = 6, RadiusY = 6 };
					RenderTarget.FillRoundedRectangle(rr, bg);
					RenderTarget.DrawRoundedRectangle(rr, edge, 1f);
					RenderTarget.FillRectangle(new SharpDX.RectangleF(x + pad - 2, y + pad + 1, accentW, h - pad * 2 - 2), bar);
					float tx = x + pad + accentW + 4, ty = y + pad;
					RenderTarget.DrawTextLayout(new SharpDX.Vector2(tx, ty), t1, main); ty += t1.Metrics.Height + gap;
					RenderTarget.DrawTextLayout(new SharpDX.Vector2(tx, ty), t2, dim); ty += t2.Metrics.Height + gap;
					if (l3.Length > 0) { RenderTarget.DrawTextLayout(new SharpDX.Vector2(tx, ty), t3, dim); ty += t3.Metrics.Height + gap; }
					for (int i = 0; i < rl.Count; i++)
					{
						int k = rows[i].Item2;
						if (k < 0)
						{
							RenderTarget.DrawLine(new SharpDX.Vector2(tx, ty + sep / 2 - 1), new SharpDX.Vector2(x + w - pad, ty + sep / 2 - 1), edge, 1f);
							ty += sep;
							continue;
						}
						RenderTarget.DrawTextLayout(new SharpDX.Vector2(tx, ty), rl[i], k == 0 ? up : k == 1 ? dn : k == 2 ? main : k == 4 ? amber : k == 5 ? dim : grey);
						ty += rl[i].Metrics.Height + gap;
					}
				}
				RenderTarget.AntialiasMode = aa;
				foreach (var t in rl) t.Dispose();
			}
		}

		#region Properties
		[Display(Name = "Corner", Order = 1, GroupName = "Box")]
		public BoxCorner Corner { get; set; }

		[Range(0, 100)]
		[Display(Name = "Background opacity %", Order = 2, GroupName = "Box")]
		public int BoxOpacity { get; set; }

		[Range(8, 24)]
		[Display(Name = "Font size", Order = 3, GroupName = "Box")]
		public int FontSize { get; set; }

		[Display(Name = "Show next session", Order = 4, GroupName = "Box")]
		public bool ShowNext { get; set; }

		[Range(0, 400)]
		[Display(Name = "Distance from top/bottom (px)", Order = 5, GroupName = "Box")]
		public int OffsetY { get; set; }

		[Display(Name = "Show VWAP / EMA / trend rows", Order = 1, GroupName = "Context (GFX2)")]
		public bool ShowContext { get; set; }

		[Range(2, 500)]
		[Display(Name = "EMA period (chart bars)", Order = 2, GroupName = "Context (GFX2)")]
		public int EmaPeriod { get; set; }

		[Display(Name = "Opening range start, ET (HHMMSS)", Order = 3, GroupName = "Context (GFX2)")]
		public int OrStartEt { get; set; }

		[Display(Name = "Opening range end, ET (HHMMSS)", Order = 4, GroupName = "Context (GFX2)")]
		public int OrEndEt { get; set; }

		[Display(Name = "Show exchange clocks", Order = 6, GroupName = "Box")]
		public bool ShowClocks { get; set; }
		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private WorldSessions[] cacheWorldSessions;
		public WorldSessions WorldSessions()
		{
			return WorldSessions(Input);
		}

		public WorldSessions WorldSessions(ISeries<double> input)
		{
			if (cacheWorldSessions != null)
				for (int idx = 0; idx < cacheWorldSessions.Length; idx++)
					if (cacheWorldSessions[idx] != null &&  cacheWorldSessions[idx].EqualsInput(input))
						return cacheWorldSessions[idx];
			return CacheIndicator<WorldSessions>(new WorldSessions(), input, ref cacheWorldSessions);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.WorldSessions WorldSessions()
		{
			return indicator.WorldSessions(Input);
		}

		public Indicators.WorldSessions WorldSessions(ISeries<double> input )
		{
			return indicator.WorldSessions(input);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.WorldSessions WorldSessions()
		{
			return indicator.WorldSessions(Input);
		}

		public Indicators.WorldSessions WorldSessions(ISeries<double> input )
		{
			return indicator.WorldSessions(input);
		}
	}
}

#endregion

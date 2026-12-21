// KeyEmas (2026-12-21, user): the EMA 55 is the line to watch; make it stand out and keep the EMA 200 in the background.
// EMA 55: thick teal (the user's habit: teal = the 55), amber while it is flat = the CHOP "magnet" (same flat test as
// WorldSessions: moved <= FlatPoints over the last FlatMinutes of chart bars). EMA 200: 2 px lavender (12-21: 1 px dim was too hard to see).
// Small "55" / "200" tags at the right edge, at the last value.
#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.NinjaScript;
#endregion

namespace NinjaTrader.NinjaScript.Indicators
{
	public class KeyEmas : Indicator
	{
		private EMA fast, slow;
		private readonly List<DateTime> times = new List<DateTime>();
		private readonly List<double> vals = new List<double>();
		private int j0;
		private bool lastFlat;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "EMA 55 thick teal (amber while flat = chop magnet) + EMA 200 thin and dim, with right-edge tags.";
				Name = "KeyEmas";
				Calculate = Calculate.OnPriceChange;
				IsOverlay = true;
				DisplayInDataBox = true;
				DrawOnPricePanel = true;
				PaintPriceMarkers = true;
				IsSuspendedWhileInactive = true;
				FastPeriod = 55;
				SlowPeriod = 200;
				FlatMinutes = 30;
				FlatPoints = 10;
				ShowTags = true;
				FastBrush = new SolidColorBrush(Color.FromRgb(0, 210, 200));
				FlatBrush = new SolidColorBrush(Color.FromRgb(245, 180, 50));
				SlowBrush = new SolidColorBrush(Color.FromRgb(190, 150, 255));
				FastBrush.Freeze(); FlatBrush.Freeze(); SlowBrush.Freeze();
				AddPlot(new Stroke(FastBrush, 3), PlotStyle.Line, "Ema55");
				AddPlot(new Stroke(SlowBrush, 2), PlotStyle.Line, "Ema200");
			}
			else if (State == State.Configure)
			{
				Plots[0].Brush = FastBrush;
				Plots[1].Brush = SlowBrush;
			}
			else if (State == State.DataLoaded)
			{
				fast = EMA(Close, FastPeriod);
				slow = EMA(Close, SlowPeriod);
			}
		}

		protected override void OnBarUpdate()
		{
			double f = fast[0];
			Values[0][0] = f;
			Values[1][0] = slow[0];
			int i = CurrentBar;
			if (times.Count == i) { times.Add(Time[0]); vals.Add(f); }
			else if (times.Count == i + 1) { times[i] = Time[0]; vals[i] = f; }
			else return;
			DateTime from = Time[0].AddMinutes(-FlatMinutes);
			if (j0 > i) j0 = i;
			while (j0 < i && times[j0] < from) j0++;
			bool flat = i >= FastPeriod && Math.Abs(f - vals[j0]) <= FlatPoints;
			PlotBrushes[0][0] = flat ? FlatBrush : FastBrush;
			lastFlat = flat;
		}

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);
			if (!ShowTags || RenderTarget == null || ChartBars == null) return;
			int last = Math.Min(ChartBars.ToIndex, CurrentBar);
			if (last < SlowPeriod) return;
			float x = chartControl.GetXByBarIndex(ChartBars, last) + 6;
			using (var fmt = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Segoe UI", SharpDX.DirectWrite.FontWeight.Bold, SharpDX.DirectWrite.FontStyle.Normal, 11))
			{
				Tag(chartScale, fmt, x, Values[0].GetValueAt(last), FastPeriod.ToString(), lastFlat ? FlatBrush : FastBrush);
				Tag(chartScale, fmt, x, Values[1].GetValueAt(last), SlowPeriod.ToString(), SlowBrush);
			}
		}

		private void Tag(ChartScale cs, SharpDX.DirectWrite.TextFormat fmt, float x, double v, string text, Brush b)
		{
			if (v > cs.MaxValue || v < cs.MinValue) return;
			float y = cs.GetYByValue(v) - 8;
			using (var dx = b.ToDxBrush(RenderTarget))
				RenderTarget.DrawText(text, fmt, new SharpDX.RectangleF(x, y, 40, 16), dx);
		}

		// keep the chart's top-left label area clean (the Indicators dialog still shows the name)
		public override string DisplayName { get { return State == State.SetDefaults ? Name : string.Empty; } }

		#region Properties
		[NinjaScriptProperty]
		[Range(1, 1000)]
		[Display(Name = "Key EMA period", Order = 1, GroupName = "Parameters")]
		public int FastPeriod { get; set; }

		[NinjaScriptProperty]
		[Range(1, 2000)]
		[Display(Name = "Slow EMA period", Order = 2, GroupName = "Parameters")]
		public int SlowPeriod { get; set; }

		[Range(1, 240)]
		[Display(Name = "Flat test window (minutes)", Order = 3, GroupName = "Parameters")]
		public int FlatMinutes { get; set; }

		[Range(0, 1000)]
		[Display(Name = "Flat if the EMA moved <= (pts)", Order = 4, GroupName = "Parameters")]
		public double FlatPoints { get; set; }

		[Display(Name = "Right-edge tags", Order = 5, GroupName = "Parameters")]
		public bool ShowTags { get; set; }

		[XmlIgnore]
		[Display(Name = "Key EMA colour", Order = 1, GroupName = "Colours")]
		public Brush FastBrush { get; set; }
		[Browsable(false)]
		public string FastBrushSerialize { get { return Serialize.BrushToString(FastBrush); } set { FastBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Key EMA colour while flat", Order = 2, GroupName = "Colours")]
		public Brush FlatBrush { get; set; }
		[Browsable(false)]
		public string FlatBrushSerialize { get { return Serialize.BrushToString(FlatBrush); } set { FlatBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Slow EMA colour", Order = 3, GroupName = "Colours")]
		public Brush SlowBrush { get; set; }
		[Browsable(false)]
		public string SlowBrushSerialize { get { return Serialize.BrushToString(SlowBrush); } set { SlowBrush = Serialize.StringToBrush(value); } }
		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private KeyEmas[] cacheKeyEmas;
		public KeyEmas KeyEmas(int fastPeriod, int slowPeriod)
		{
			return KeyEmas(Input, fastPeriod, slowPeriod);
		}

		public KeyEmas KeyEmas(ISeries<double> input, int fastPeriod, int slowPeriod)
		{
			if (cacheKeyEmas != null)
				for (int idx = 0; idx < cacheKeyEmas.Length; idx++)
					if (cacheKeyEmas[idx] != null && cacheKeyEmas[idx].FastPeriod == fastPeriod && cacheKeyEmas[idx].SlowPeriod == slowPeriod && cacheKeyEmas[idx].EqualsInput(input))
						return cacheKeyEmas[idx];
			return CacheIndicator<KeyEmas>(new KeyEmas(){ FastPeriod = fastPeriod, SlowPeriod = slowPeriod }, input, ref cacheKeyEmas);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.KeyEmas KeyEmas(int fastPeriod, int slowPeriod)
		{
			return indicator.KeyEmas(Input, fastPeriod, slowPeriod);
		}

		public Indicators.KeyEmas KeyEmas(ISeries<double> input , int fastPeriod, int slowPeriod)
		{
			return indicator.KeyEmas(input, fastPeriod, slowPeriod);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.KeyEmas KeyEmas(int fastPeriod, int slowPeriod)
		{
			return indicator.KeyEmas(Input, fastPeriod, slowPeriod);
		}

		public Indicators.KeyEmas KeyEmas(ISeries<double> input , int fastPeriod, int slowPeriod)
		{
			return indicator.KeyEmas(input, fastPeriod, slowPeriod);
		}
	}
}

#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using DropScope.Core;

namespace DropScope.UI
{
    internal static class ReportView
    {
        // Kept for the life of the app: RichTextBox may keep referencing the Font objects it was given.
        private static readonly Font title = AllScope.Theme.Font(14f, true);
        private static readonly Font sub = AllScope.Theme.Font(10f);
        private static readonly Font head = AllScope.Theme.Font(11f, true);
        private static readonly Font body = AllScope.Theme.Font(9.5f);
        private static readonly Font bodyB = AllScope.Theme.Font(9.5f, true);
        private static readonly Font small = AllScope.Theme.Font(8.75f);
        private static readonly Font mono = new Font("Consolas", 9f * AllScope.Theme.TextScale);
        private static readonly Font monoB = new Font("Consolas", 9.5f * AllScope.Theme.TextScale, FontStyle.Bold);

        public static void Render(RichTextBox rtb, List<ReportLine> lines)
        {
            // Nothing changed since last time: leave it alone (no flicker, scroll position kept).
            string sig = string.Join("\n", lines.Select(l => (int)l.Style + "|" + l.Text));
            if (rtb.Tag as string == sig) return;
            rtb.Tag = sig;
            // A read-only RichTextBox plays the Windows "can't do that" sound when its formatting is changed in code.
            // Unlock it while the report is written, then lock it again.
            bool ro = rtb.ReadOnly;
            rtb.ReadOnly = false;
            try { RenderCore(rtb, lines); }
            finally { rtb.ReadOnly = ro; }
        }

        private static void RenderCore(RichTextBox rtb, List<ReportLine> lines)
        {
            rtb.SuspendLayout();
            rtb.Clear();
            {
                foreach (var l in lines)
                {
                    switch (l.Style)
                    {
                        case LineStyle.Title: Add(rtb, l.Text, title, Theme.Header, 0); break;
                        case LineStyle.Subtitle: Add(rtb, l.Text, sub, Theme.Text, 0); break;
                        case LineStyle.Heading: Add(rtb, "", small, Theme.Text, 0); Add(rtb, l.Text, head, Theme.Accent, 0); break;
                        case LineStyle.Bullet: Add(rtb, "•  " + l.Text, body, Theme.Text, 18, 12); break;
                        case LineStyle.Step: Add(rtb, l.Text, body, Theme.Text, 18, 16); break;
                        case LineStyle.Good: Add(rtb, "✔  " + l.Text, body, Theme.Good, 6, 16); break;
                        case LineStyle.Warn: Add(rtb, "!  " + l.Text, body, Theme.Warn, 6, 12); break;
                        case LineStyle.Bad: Add(rtb, "✖  " + l.Text, body, Theme.Bad, 6, 16); break;
                        case LineStyle.Muted: Add(rtb, l.Text, small, Theme.Muted, 0); break;
                        case LineStyle.Mono: Add(rtb, l.Text, mono, Theme.Text, 6); break;
                        case LineStyle.Bar:
                            {
                                int n = (int)Math.Round(Math.Max(0, Math.Min(1, l.Value)) * 16);
                                rtb.SelectionStart = rtb.TextLength;
                                rtb.SelectionIndent = 6; rtb.SelectionHangingIndent = 0;
                                rtb.SelectionFont = monoB; rtb.SelectionColor = l.Value >= 0.4 ? Theme.Bad : l.Value >= 0.15 ? Theme.Warn : Theme.Muted;
                                rtb.SelectedText = new string('█', n);
                                rtb.SelectionColor = Theme.Grid;
                                rtb.SelectedText = new string('█', 16 - n);
                                rtb.SelectionColor = Theme.Text; rtb.SelectionFont = monoB;
                                rtb.SelectedText = " " + l.Label.PadLeft(4) + "  ";
                                rtb.SelectionFont = bodyB;
                                rtb.SelectedText = l.Text + "\n";
                                break;
                            }
                        default: Add(rtb, l.Text, body, Theme.Text, 0); break;
                    }
                }
            }
            rtb.SelectionStart = 0;
            rtb.ScrollToCaret();
            rtb.ResumeLayout();
        }

        private static void Add(RichTextBox rtb, string text, Font f, Color c, int indent, int hanging = 0)
        {
            rtb.SelectionStart = rtb.TextLength;
            rtb.SelectionLength = 0;
            rtb.SelectionIndent = indent;
            rtb.SelectionHangingIndent = hanging;
            rtb.SelectionFont = f;
            rtb.SelectionColor = c;
            rtb.SelectedText = text + "\n";
        }
    }
}

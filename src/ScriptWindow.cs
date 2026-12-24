namespace AllScope
{
    /// <summary>
    /// The ending every PowerShell window AllScope opens gets: when the script finishes it says so and closes by itself
    /// after a few seconds (press any key to keep it open and read it); if the script stops on an error it stays open
    /// until you press Enter. Single quotes only, so it fits in -Command "...".
    /// </summary>
    public static class ScriptWindow
    {
        public const string Start =
            "trap { Write-Host ''; Write-Host ('Stopped: ' + $_) -ForegroundColor Red; Write-Host 'Press Enter to close this window.' -ForegroundColor Yellow; [void](Read-Host); exit 1 }; ";

        public const string End =
            "; Write-Host ''; Write-Host 'Done. This window closes in 5 seconds (press any key to keep it open).' -ForegroundColor Green; " +
            "$keep = $false; for ($i = 0; $i -lt 50; $i++) { if ([Console]::KeyAvailable) { [void][Console]::ReadKey($true); $keep = $true; break }; Start-Sleep -Milliseconds 100 }; " +
            "if ($keep) { Write-Host 'Kept open. Press Enter to close it.'; [void](Read-Host) }";

        /// <summary>
        /// PowerShell's arguments for running <paramref name="command"/> as plain text, so Task Manager, logs and antivirus
        /// see exactly what runs (never -EncodedCommand). RemoteSigned lets Windows' own modules load on a default PC.
        /// </summary>
        public static string Args(string command, bool interactive)
        {
            return "-NoProfile " + (interactive ? "" : "-NonInteractive ") + "-ExecutionPolicy RemoteSigned -Command " + Quote(command);
        }

        /// <summary>Quotes one argument the way Windows programs read it back (backslashes before a quote are doubled).</summary>
        internal static string Quote(string s)
        {
            var sb = new System.Text.StringBuilder("\"");
            int slashes = 0;
            foreach (char c in s ?? "")
            {
                if (c == '\\') { slashes++; continue; }
                sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                slashes = 0;
                sb.Append(c);
            }
            return sb.Append('\\', slashes * 2).Append('"').ToString();
        }

        /// <summary>Wraps a one-line script (statements joined with ';').</summary>
        public static string Wrap(string oneLine) { return Start + oneLine + End; }
    }
}

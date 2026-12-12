namespace AllScope
{
    /// <summary>
    /// The ending every PowerShell window AllScope opens gets: when the script finishes it says so and closes by itself
    /// after a few seconds (press any key to keep it open and read it); if the script stops on an error it stays open
    /// until you press Enter. Single quotes only, so it fits in -Command "..." as well as -EncodedCommand.
    /// </summary>
    public static class ScriptWindow
    {
        public const string Start =
            "trap { Write-Host ''; Write-Host ('Stopped: ' + $_) -ForegroundColor Red; Write-Host 'Press Enter to close this window.' -ForegroundColor Yellow; [void](Read-Host); exit 1 }; ";

        public const string End =
            "; Write-Host ''; Write-Host 'Done. This window closes in 5 seconds (press any key to keep it open).' -ForegroundColor Green; " +
            "$keep = $false; for ($i = 0; $i -lt 50; $i++) { if ([Console]::KeyAvailable) { [void][Console]::ReadKey($true); $keep = $true; break }; Start-Sleep -Milliseconds 100 }; " +
            "if ($keep) { Write-Host 'Kept open. Press Enter to close it.'; [void](Read-Host) }";

        /// <summary>Wraps a one-line script (statements joined with ';').</summary>
        public static string Wrap(string oneLine) { return Start + oneLine + End; }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DM_Einzelprojekt_AHain
{
    internal class Program
    {
    static void Main(string[] args)
    {
        //schrift auf türkis weils mir besser gefällt
        Console.ForegroundColor = ConsoleColor.Cyan;
            Console.Clear();

            //net-klasse ServicePointManager verwendet Verschlüsselungsprotokoll TLS 1.2 für sichere https-downloads
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

        //wo die downloads landen sollen 
        var downloadDirectory = @"C:\Users\sebis\Downloads";

        //falls es den ornder nicht gibt, wird einer erstellt
        Directory.CreateDirectory(downloadDirectory);

        //erstellt/legt fest wie viele worker parallel laufen und wo es gespeichert wird
        using (var downloadManager = new DownloadManager(downloadTaskCount: 3, downloadDirectory: downloadDirectory))
        {
            //zeigt infos an, ganz am anfang beim starten
            PrintIntro(downloadDirectory);

            //macht die eingabe schleife
            RunMenu(downloadManager);
        }
    }

    //eingabe schleife
    private static void RunMenu(DownloadManager downloadManager)
    {

        while (true)
        {
            Console.Write("\nWas möchtest du tun? (H: Hinzufügen, A: Anzeigen, S: Starten, P: Pausieren <id>, F: Fortsetzen <id>, B: Beenden): ");
            var command = Console.ReadLine();

            if (string.IsNullOrWhiteSpace(command))
            {
                //leere eingaben werden ignoriert
                continue;
            }

            //unnötiges wird entfernt z.b whitespaces
            var trimmedCommand = command.Trim();

            //für Case Sensitivity auf kleinbuchstaben umwandeln
            var lowerCommand = trimmedCommand.ToLowerInvariant();

            //vergleicht eingabe und wählt passendes case aus
            switch (lowerCommand)
            {
                case "h":
                    DownloadHinzufuegen(downloadManager);
                    break;
                case "a":
                    ZeigeDownloads(downloadManager);
                    break;
                case "s":
                    downloadManager.Start();
                    Console.WriteLine("Worker wurden gestartet, neue Downloads laufen jetzt parallel.");
                    break;
                case "b":
                    Console.WriteLine("Programm wird beendet, laufende Downloads werden sauber gestoppt.");
                    return;
                default:
                    if (lowerCommand.StartsWith("p "))
                    {
                        PausiereDownload(downloadManager, trimmedCommand);
                    }
                    else if (lowerCommand.StartsWith("f "))
                    {
                        FortsetzeDownload(downloadManager, trimmedCommand);
                    }
                    else
                    {
                        Console.WriteLine("Bitte die oben genannten Befehle eingeben!.");
                    }
                    break;
            }
        }
    }
    private static void DownloadHinzufuegen(DownloadManager downloadManager)
    {
        //liest die eingegebene url 
        Console.Write("URL: ");
        var url = Console.ReadLine();

        if (string.IsNullOrWhiteSpace(url))
        {
            Console.WriteLine("Bitte eine URL eingeben.");
            return;
        }
        //liest den eingegebenen dateinamen, falls leer dann wird der automatisch erstellt
        Console.Write("Dateiname (leer = automatisch): ");
        var fileName = Console.ReadLine();

        //erstellt neuen task und legt den in die warteschlange
        var task = downloadManager.Enqueue(url.Trim(), fileName);
        Console.WriteLine("Download #{0} wurde zur Warteschlange hinzugefügt.", task.Id);
    }

    //text für live ansicht
    private static void ZeigeDownloads(DownloadManager downloadManager)
    {
        Console.WriteLine("Live-Ansicht aktiv. Drücke eine Taste, um zur Eingabe zurueckzukehren.");

        while (!Console.KeyAvailable)
        {
            //anzeige beim start
            Console.Clear();
            Console.WriteLine("Download Manager mit Multithreading");
            Console.WriteLine("Live-Ansicht der Downloads");
            Console.WriteLine("Drücke eine Taste zum Beenden der Ansicht.\n");

            //zeigt die im moment laufenden downloads an
            ZeigeLaufendeDownloads(downloadManager);

            //sleep damit es noch lesbar ist / weniger flackert
            Thread.Sleep(250);
        }

        //wenn man eine taste drückt geht man wieder raus aus der ansicht
        Console.ReadKey(true);
    }

        //zeigt die downloads im moment an, wo sie gedownloadet werden
        private static void ZeigeLaufendeDownloads(DownloadManager downloadManager)
    {
        //zeigt sortierte liste der downloads an
        var tasks = downloadManager.GetDownloads();

        if (tasks.Count == 0)
        {
            Console.WriteLine("Keine Downloads vorhanden.");
            return;
        }

        foreach (var task in tasks)
        {
                //wenn größe unbekannt ist wird ein fragezeichen angezeigt
                var totalBytesText = task.TotalBytes.HasValue ? FormatiereBytes(task.TotalBytes.Value) : "?";

            //formatiert die ausgabezeile für jeden download
            var message = string.Format(
                "#{0} | {1} | {2}% | {3} | {4}/{5}",
                task.Id,
                task.Status,
                task.ProgressPercentage.ToString("0.0"),
                task.FileName,
                FormatiereBytes(task.DownloadedBytes),
                totalBytesText);

            if (!string.IsNullOrWhiteSpace(task.ErrorMessage))
            {
                message += " | Fehler: " + task.ErrorMessage;
            }

            Console.WriteLine(message);
        }
    }

    private static void PrintIntro(string downloadDirectory)
    {
        Console.WriteLine("Download Manager mit Multithreading");
        Console.WriteLine("Max 3 downloads gleichzeitig, rest wird gehalten.");
        Console.WriteLine("Downloads werden gespeichert in: " + downloadDirectory);
        Console.WriteLine("Befehle: (H: Hinzufügen, A: Anzeigen, S: Starten, P <id>: Pausieren <id>, F <id>: Fortsetzen <id>, B: Beenden)");
    }

    //pausiert download mithilfe der id
    private static void PausiereDownload(DownloadManager downloadManager, string command)
    {
        //liest befehlt wie z.b "P 5" aus
        var id = ParseTaskId(command, "P");
        if (!id.HasValue)
        {
            Console.WriteLine("Bitte verwende: P <id>");
            return;
        }

        string message;
        downloadManager.Pausiere(id.Value, out message);
        Console.WriteLine(message);
    }

    //setzt download fort mithilfe der id
    private static void FortsetzeDownload(DownloadManager downloadManager, string command)
    {
        //liest befehlt wie z.b "F 5" aus (das gleiche wie ab zeile 185)
        var id = ParseTaskId(command, "F");
        if (!id.HasValue)
        {
            Console.WriteLine("Bitte verwende: F <id>");
            return;
        }

        string message;
        downloadManager.SetzeFort(id.Value, out message);
        Console.WriteLine(message);
    }

        //liest die id aus dem befehlt aus z.b "P 5" oder "F 5"; gibt id zurück oder null wen ungültig
        private static int? ParseTaskId(string command, string keyword)
    {
        //macht das keyword/schlüsselwort "P" raus und trimmt den text von irgenwelchen whitespaces
        var idText = command.Substring(keyword.Length).Trim();
        int id;

        //gibt id zurück oder null wenn ungültig
        return int.TryParse(idText, out id) ? (int?)id : null;
    }

    //formatiert bytes in lesbare einheiten wie z.b kb, mb oder gb
    private static string FormatiereBytes(long bytes)
    {
        var units = new[] { "B", "KB", "MB", "GB" };
        var value = (double)bytes;
        var unitIndex = 0;

        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            //rechnet in nächst größere einheit um
            value /= 1024;
            unitIndex++;
        }

            //zeigt größe mit einer nachkommastelle und passender einheit an
            return value.ToString("0.0") + " " + units[unitIndex];
    }
}
}

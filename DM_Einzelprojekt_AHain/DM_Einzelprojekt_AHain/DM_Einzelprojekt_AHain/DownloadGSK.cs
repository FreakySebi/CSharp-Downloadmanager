using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Policy;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.IO;

namespace DM_Einzelprojekt_AHain
{
    internal class DownloadGSK
    {
        public DownloadGSK(int id, string url, string targetPath)
        {
            Id = id;
            Url = url;
            TargetPath = targetPath;
            FileName = Path.GetFileName(targetPath);
            Status = DownloadStatus.Warteschlange;
        }

        //Sperre um gleichzeitigen zugriff zu verhindern
        public object SyncRoot { get; } = new object();

        //Id halt
        public int Id { get; }

        //Url für den download
        public string Url { get; }

        //wo der download hin soll
        public string TargetPath { get; }

        //wie der download heißen soll
        public string FileName { get; }

        //status des downloads
        public DownloadStatus Status { get; set; }

        //fortschritt in prozent
        public double ProgressPercentage { get; set; }

        //heruntergeladene bytes
        public long DownloadedBytes { get; set; }

        //gesamte bytes
        public long? TotalBytes { get; set; }

        //ausgabe text für fehler
        public string ErrorMessage { get; set; }

        //ob pausieren angefordert wurde
        public bool PauseRequested { get; set; }

        //version der warteschlange
        public int QueueVersion { get; set; }

        //cancellation token für den download
        public CancellationTokenSource ActiveDownloadCancellation { get; set; }

        //erstellungs datum/uhrzeit des downloads
        public DateTime CreatedAt { get; } = DateTime.Now;
    }

    //die verschiedenen zustände
    public enum DownloadStatus
    {
        Warteschlange,
        Laedt,
        Pausiert,
        Abgeschlossen,
        Fehlgeschlagen
    }
}

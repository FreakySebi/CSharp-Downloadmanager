using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace DM_Einzelprojekt_AHain
{
    //zum schließen der threads
    internal class DownloadManager : IDisposable
    {
        //alles im readonly um änderungen zu vermeiden
        //warteschlange der tasks die als nächstes kommen
        private readonly Queue<QueuedTask> queue = new Queue<QueuedTask>();

        //speichert downloads über Id
        private readonly Dictionary<int, DownloadGSK> tasks = new Dictionary<int, DownloadGSK>();

        //zum abbrechen der downloads, es sendet ein abbruchsignal an die threads
        private readonly CancellationTokenSource cancellationTokenSource = new CancellationTokenSource();

        //speichert gestartete downloads
        private readonly List<Task> downloadTasks = new List<Task>();

        //sperrt die zugriffe auf die downloads, um race conditions zu vermeiden
        private readonly object QueueLock = new object();

        /* weckt die threads auf, wenn platz frei wird. SemaphoreSlim kontrolliert aber nicht wie viele threads gerade laufen, verhindert nur "das aufwecken wenn kein platz ist" */
        private readonly SemaphoreSlim queuedSignal = new SemaphoreSlim(0);

        //wird verwendet um die HTTPS-Downloads aus dem Internet zu laden
        private readonly HttpClient httpClient = new HttpClient();

        //speicherung des zielordners für die downloads (Wo sie dann hin gespeichert werden)
        private readonly string downloadDirectory;

        //speichert wie viele downloads gleichzeitig laufen dürfen/sollen
        private readonly int downloadTaskCount;

        //merkt sich die nächste id für die downloads für einen neuen download
        private int nextId;

        //merkt sich ob die Tasks gestartet wurden, um zu verhindern das sie mehrfach gestartet werden
        private bool started;

        //setzt downloadordner und anzahl der gleichzeitigen downloads
        public DownloadManager(string downloadDirectory, int downloadTaskCount)
        {
            this.downloadDirectory = downloadDirectory;
            this.downloadTaskCount = downloadTaskCount;
        }

        //erstellt einen downloadtask und macht diesen in die warteschlange
        public DownloadGSK Enqueue(string url, string fileName)
        {
            var id = Interlocked.Increment(ref nextId);
            var safeFileName = BuildFileName(url, fileName, id);
            var targetPath = Path.Combine(downloadDirectory, safeFileName);
            var task = new DownloadGSK(id, url, targetPath);


            lock (task.SyncRoot)
            {
                task.QueueVersion++;
            }

            lock (QueueLock)
            {
                tasks[task.Id] = task;
            }

            //task in warteschlange stellen
            EnqueueInternal(task);
            return task;
        }

        //sortiert die tasks nach id und gibt sie aus
        public IReadOnlyList<DownloadGSK> GetDownloads()
        {
            lock (QueueLock)
            {
                return tasks.Values.OrderBy(Task => Task.Id).ToList();
            }
        }

        //pausiert task/download per id
        public bool Pausiere(int taskId, out string message)
        {
            var task = FindTask(taskId);
            if (task == null)
            {
                message = "Download nicht gefunden.";
                return false;
            }

            lock (task.SyncRoot)
            {
                if (task.Status == DownloadStatus.Abgeschlossen)
                {
                    message = "Abgeschlossene Downloads können nicht pausiert werden.";
                    return false;
                }

                if (task.Status == DownloadStatus.Pausiert)
                {
                    message = "Download ist bereits pausiert.";
                    return false;
                }

                if (task.Status == DownloadStatus.Warteschlange)
                {
                    task.PauseRequested = true;
                    task.Status = DownloadStatus.Pausiert;
                    message = "Wartender Download pausiert.";
                    return true;
                }

                if (task.Status == DownloadStatus.Laedt)
                {
                    task.PauseRequested = true;

                    if (task.ActiveDownloadCancellation != null)
                    {
                        task.ActiveDownloadCancellation.Cancel();
                    }

                    message = "Pausieren angefordert.";
                    return true;
                }

                message = "Download kann nicht pausiert werden.";
                return false;
            }
        }

        //setzt fort per id, fast wie pausieren
        public bool SetzeFort(int taskId, out string message)
        {
            var task = FindTask(taskId);
            if (task == null)
            {
                message = "Download nicht gefunden.";
                return false;
            }

            lock (task.SyncRoot)
            {
                if (task.Status != DownloadStatus.Pausiert && task.Status != DownloadStatus.Fehlgeschlagen)
                {
                    message = "Nur pausierte oder fehlgeschlagene Downloads können fortgesetzt werden.";
                    return false;
                }

                //zustand erneut setzen
                task.PauseRequested = false;
                task.ErrorMessage = null;
                task.Status = DownloadStatus.Warteschlange;

                task.QueueVersion++;
            }

            EnqueueInternal(task);
            message = "Download wird in warteschlange gesetzt.";
            return true;
        }

        // startet download threads
        public void Start()
        {
            //verhindert mehrfaches starten 
            if (started)
            {
                return;
            }

            started = true;

            //erstellt die worker für jeden task
            for (var i = 0; i < downloadTaskCount; i++)
            {
                downloadTasks.Add(Task.Run(() => TaskLoopAsync(cancellationTokenSource.Token)));
            }
        }

        //schleife für die worker
        private async Task TaskLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                //schläft bis signialisiert wird das ein task in warteschlange ist
                try
                {
                    await queuedSignal.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                QueuedTask queuedTask;
                lock (QueueLock)
                {
                    //wenn kein task in warteschlange, erneut weiter (spurios wakeup)
                    if (queue.Count == 0)
                    {
                        continue;
                    }
                    queuedTask = queue.Dequeue();
                }

                var task = queuedTask.Task;

                lock (task.SyncRoot)
                {
                    //version und status prüfen, wenn keine übereinstimmung,  weiter
                    if (queuedTask.Version != task.QueueVersion || task.Status != DownloadStatus.Warteschlange)
                    {
                        continue;
                    }
                }

                try
                {
                    await DownloadAsync(task, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    //globaler abbruch, worker wird beendet
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }
                }
                catch (Exception ex)
                {
                    //bei fehlern wird status zu fehlgeschlagen geändert
                    lock (task.SyncRoot)
                    {
                        task.Status = DownloadStatus.Fehlgeschlagen;
                        //task.ErrorMessage = BuildErrorMessage(ex);
                        task.ActiveDownloadCancellation = null;
                    }
                }
            }
        }

        //http-download wird hier ausgeführt
        private async Task DownloadAsync(DownloadGSK task, CancellationToken cancellationToken)
        {
            //falls globaler abbruch wird es abgebrochen
            CancellationTokenSource linkedTokenSource = null;

            try
            {
                long existingBytes;

                lock (task.SyncRoot)
                {
                    task.Status = DownloadStatus.Laedt;
                    task.ErrorMessage = null;

                    //prüft ob datei schon existiert um fort zu fahren
                    if (File.Exists(task.TargetPath))
                    {
                        existingBytes = new FileInfo(task.TargetPath).Length;
                    }
                    else
                    {
                        existingBytes = 0;
                    }

                    task.DownloadedBytes = existingBytes;
                    //download spezifischen token speichern
                    linkedTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    task.ActiveDownloadCancellation = linkedTokenSource;
                }

                using (var request = new HttpRequestMessage(HttpMethod.Get, task.Url))
                {
                    //range header für wenn datei schon existiert um fort zu fahren
                    if (existingBytes > 0)
                    {
                        request.Headers.Range = new RangeHeaderValue(existingBytes, null);
                    }

                    using (var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linkedTokenSource.Token))
                    {
                        response.EnsureSuccessStatusCode();

                        //wenn server keinen range request unterstützt, von vorne anfangen
                        if (existingBytes > 0 && response.StatusCode != HttpStatusCode.PartialContent)
                        {
                            existingBytes = 0;

                            lock (task.SyncRoot)
                            {
                                task.DownloadedBytes = 0;
                            }
                        }

                        //gesamtgröße berehcnen der bytes + noch zu ladenden bytes
                        var contentLength = response.Content.Headers.ContentLength;
                        lock (task.SyncRoot)
                        {
                            if (contentLength.HasValue)
                            {
                                task.TotalBytes = existingBytes + contentLength.Value;
                            }
                            else
                            {
                                task.TotalBytes = null;
                            }
                        }

                        //append wenn ein teil der datei schon vorhanden ist, sonst neu erstellen
                        FileMode fileMode;
                        if (existingBytes > 0)
                        {
                            fileMode = FileMode.Append;
                        }
                        else
                        {
                            fileMode = FileMode.Create;
                        }

                        using (var inputStream = await response.Content.ReadAsStreamAsync())
                        using (var outputStream = new FileStream(task.TargetPath, fileMode, FileAccess.Write, FileShare.None))
                        {
                            //puffer von 8kb zum speichern
                            var buffer = new byte[8192];
                            int bytesRead;

                            //daten in blöcken lesen und speichern auf die festplatte
                            while ((bytesRead = await inputStream.ReadAsync(buffer, 0, buffer.Length, linkedTokenSource.Token)) > 0)
                            {
                                await outputStream.WriteAsync(buffer, 0, bytesRead, linkedTokenSource.Token);

                                //fortschritt aktualisieren
                                lock (task.SyncRoot)
                                {
                                    task.DownloadedBytes += bytesRead;

                                    if (task.TotalBytes.HasValue && task.TotalBytes.Value > 0)
                                    {
                                        task.ProgressPercentage = task.DownloadedBytes * 100d / task.TotalBytes.Value;
                                    }
                                }
                            }
                        }
                    }
                }
                //wenn fertig, status auf abgeschlossen ändern
                lock (task.SyncRoot)
                {
                    task.ProgressPercentage = 100;
                    task.Status = DownloadStatus.Abgeschlossen;
                    task.ActiveDownloadCancellation = null;
                    task.PauseRequested = false;
                }
            }
            catch (OperationCanceledException)
            {
                lock (task.SyncRoot)
                {
                    task.ActiveDownloadCancellation = null;

                    //pausieren wenn angefordert
                    if (task.PauseRequested)
                    {
                        task.Status = DownloadStatus.Pausiert;
                        task.ErrorMessage = null;
                        return;
                    }
                }
                throw;
            }
            finally
            {
                // linkedToken wird immer dispoesd um resourcen frei zu machen 
                if (linkedTokenSource != null)
                {
                    linkedTokenSource.Dispose();
                }
            }
        }

        //findet task per id, wenn nicht gefunden, dann null ausgeben
        private DownloadGSK FindTask(int taskId)
        {
            lock (QueueLock)
            {
                DownloadGSK task;
                if (tasks.TryGetValue(taskId, out task))
                {
                    return task;
                }
                else
                {
                    return null;
                }
            }
        }

        //worker in warteschlange setzen
        private void EnqueueInternal(DownloadGSK task)
        {
            lock (QueueLock)
            {
                queue.Enqueue(new QueuedTask(task, task.QueueVersion));
            }
            //worker aufwecken
            queuedSignal.Release();
        }

        //erstellung des dateinamens wenn keiner übergeben wurde
        private static string BuildFileName(string url, string fileName, int id)
        {
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                return fileName.Trim();
            }

            Uri uri;
            if (Uri.TryCreate(url, UriKind.Absolute, out uri))
            {
                var lastSegment = uri.Segments.LastOrDefault();
                if (!string.IsNullOrWhiteSpace(lastSegment))
                {
                    var cleaned = lastSegment.Trim('/');
                    if (!string.IsNullOrWhiteSpace(cleaned))
                    {
                        return cleaned;
                    }
                }
            }

            //fallback wenn kein name erstellt werden kann
            return "download_" + id + ".bin";
        }

        //versuch eine fehlermeldung zu erstellen (funktioniert nicht richtig) hab keine zeit mehr das zu fixen
        /*private string BuildErrorMessage(Exception ex)
        {
            if (ex.InnerException = null)
            {
                return BuildErrorMessage(ex.InnerException);
            }
            return ex.Mesage;
        }*/

        //beendet die worker threads und gibt die resourcen frei
        public void Dispose()
        {
            //alle worker und downloadtasks abbrechen
            cancellationTokenSource.Cancel();
            lock (QueueLock)
            {
                foreach (var task in tasks.Values)
                {
                    lock (task.SyncRoot)
                    {
                        if (task.ActiveDownloadCancellation != null)
                        {
                            task.ActiveDownloadCancellation.Cancel();
                        }
                    }
                }
            }
            //max wartezeit auf worker, 3 sekunden
            try
            {
                Task.WaitAll(downloadTasks.ToArray(), TimeSpan.FromSeconds(3));
            }
            catch (AggregateException)
            {
            }
            cancellationTokenSource.Dispose();
            httpClient.Dispose();
            queuedSignal.Dispose();
        }

        //hilfsklasse für die warteschlange damit man die version des tasks speichern kann um zu verhindern das alte tasks ausgeführt werden
        private sealed class QueuedTask
        {
            public QueuedTask(DownloadGSK task, int version)
            {
                Task = task;
                Version = version;
            }
            public DownloadGSK Task { get; }
            //version des enqueuens im moment, stimmt dieser nicht mehr wird der übersprungen, weil alter task
            public int Version { get; }
        }
    }
}

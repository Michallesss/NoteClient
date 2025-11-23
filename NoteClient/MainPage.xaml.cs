using NoteClient.Core;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace NoteClient
{
    public partial class MainPage : ContentPage, INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public ObservableCollection<Note> NotesCollection { get; set; } = new ObservableCollection<Note>();

        private Note _selectedNote;
        public Note SelectedNote
        {
            get => _selectedNote;
            set
            {
                if (_selectedNote != value)
                {
                    _selectedNote = value;
                    OnPropertyChanged();
                    TitleEntry.Text = value?.Title;
                    ContentEditor.Text = value?.Body;
                    TitleEntry.IsEnabled = value != null && !_isAddingNew;
                    ContentEditor.IsEnabled = value != null || _isAddingNew;
                }
            }
        }

        private bool _isAddingNew = false;

        private TcpClient _client;
        private NetworkStream _stream;
        private bool _isConnected = false;

        public MainPage()
        {
            InitializeComponent();
            BindingContext = this;
        }

        private async void OnConnectClicked(object sender, EventArgs e)
        {
            if (_isConnected) return;

            try
            {
                StatusLabel.Text = "Łączenie...";
                _client = new TcpClient();

                string ip = DeviceInfo.Platform == DevicePlatform.Android ? "10.0.2.2" : "127.0.0.1";

                await _client.ConnectAsync(ip, 8888);
                _stream = _client.GetStream();
                _isConnected = true;

                StatusLabel.Text = "Połączono";
                StatusLabel.TextColor = Colors.LightGreen;

                _ = Task.Run(ReceiveLoop);
            }
            catch (Exception ex)
            {
                await DisplayAlert("Błąd", $"Nie można połączyć: {ex.Message}", "OK");
                StatusLabel.Text = "Błąd połączenia";
                StatusLabel.TextColor = Colors.Red;
            }
        }

        private void OnNoteSelected(object sender, SelectionChangedEventArgs e)
        {
            _isAddingNew = false;
            var selectedNote = e.CurrentSelection.FirstOrDefault() as Note;
            SelectedNote = selectedNote;
        }

        private void OnNewNoteClicked(object sender, EventArgs e)
        {
            _isAddingNew = true;
            SelectedNote = new Note { Title = "Nowa notatka", Body = "", Tags = new List<string> { "draft" }, Version = 1 };
            NotesList.SelectedItem = null;
            TitleEntry.IsEnabled = true;
            ContentEditor.IsEnabled = true;
        }

        private async void OnEditNoteClicked(object sender, EventArgs e)
        {
            if (!_isConnected) { await DisplayAlert("Info", "Najpierw połącz się z serwerem.", "OK"); return; }
            if (SelectedNote == null) return;

            if (string.IsNullOrWhiteSpace(TitleEntry.Text) || string.IsNullOrWhiteSpace(ContentEditor.Text))
            {
                await DisplayAlert("Błąd", "Wypełnij tytuł i treść.", "OK");
                return;
            }

            SelectedNote.Title = TitleEntry.Text;
            SelectedNote.Body = ContentEditor.Text;

            await SendNoteToSever(SelectedNote);

            _isAddingNew = false;
        }

        private async void OnDeleteClicked(object sender, EventArgs e)
        {
            if (!_isConnected) return;

            string titleToDelete = (sender as Button)?.CommandParameter as string;

            if (string.IsNullOrEmpty(titleToDelete))
            {
                await DisplayAlert("Błąd", "Nie można określić, którą notatkę usunąć.", "OK");
                return;
            }

            if (!await DisplayAlert("Potwierdzenie", $"Czy na pewno usunąć '{titleToDelete}'?", "Tak", "Anuluj"))
            {
                return;
            }

            var noteStub = new Note { Title = titleToDelete };
            string json = JsonSerializer.Serialize(noteStub);

            await Protocol4P.SendFrameAsync(_stream, Protocol4P.TYPE_DELETE, json);
        }

        private async Task SendNoteToSever(Note note)
        {
            var payload = new Note
            {
                Title = note.Title,
                Created = note.Created ?? DateTime.Now.ToString("s"),
                Encrypted = true,
                Body = CryptoEngine.Encrypt(note.Body),
                Tags = note.Tags,
                Version = note.Version
            };

            string json = JsonSerializer.Serialize(payload);
            await Protocol4P.SendFrameAsync(_stream, Protocol4P.TYPE_NOTE, json);
            await DisplayAlert("Info", "Wysłano do serwera. Oczekuję na synchronizację.", "OK");
        }

        private async Task ReceiveLoop()
        {
            try
            {
                while (_isConnected)
                {
                    var frame = await Protocol4P.ReadFrameAsync(_stream);
                    if (frame == null) break;

                    MainThread.BeginInvokeOnMainThread(async () =>
                    {
                        switch (frame.Type)
                        {
                            case Protocol4P.TYPE_MSG:
                                StatusLabel.Text = $"Serwer: {frame.JsonPayload}";
                                break;

                            case Protocol4P.TYPE_NOTE:
                                HandleIncomingNote(frame.JsonPayload);
                                break;

                            case Protocol4P.TYPE_DELETE:
                                HandleIncomingDelete(frame.JsonPayload);
                                break;

                            case Protocol4P.TYPE_UPDATE_SIGNAL:
                                await DisplayAlert("System", "Serwer wymusił pełną synchronizację...", "OK");
                                NotesCollection.Clear();
                                await Protocol4P.SendFrameAsync(_stream, Protocol4P.TYPE_REQ_SYNC, "{}");
                                break;
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                MainThread.BeginInvokeOnMainThread(() => StatusLabel.Text = $"Rozłączono: {ex.Message}");
                _isConnected = false;
            }
        }

        private void HandleIncomingNote(string json)
        {
            try
            {
                var note = JsonSerializer.Deserialize<Note>(json);
                if (note.Encrypted)
                {
                    note.Body = CryptoEngine.Decrypt(note.Body);
                }

                var existing = NotesCollection.FirstOrDefault(n => n.Title == note.Title);
                if (existing != null)
                {
                    int idx = NotesCollection.IndexOf(existing);
                    NotesCollection[idx] = note;
                }
                else
                {
                    NotesCollection.Add(note);
                }

                if (SelectedNote != null && SelectedNote.Title == note.Title)
                {
                    SelectedNote = note;
                }
            }
            catch { /* Ignoruje błędy parsowania */ }
        }

        private void HandleIncomingDelete(string json)
        {
            var noteDel = JsonSerializer.Deserialize<Note>(json);
            var toRemove = NotesCollection.FirstOrDefault(n => n.Title == noteDel.Title);

            if (toRemove != null)
            {
                NotesCollection.Remove(toRemove);
                if (SelectedNote != null && SelectedNote.Title == toRemove.Title)
                {
                    SelectedNote = null;
                }
            }
        }

        protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
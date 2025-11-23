using NoteClient.Core;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace NoteClient
{
    // Implementacja INotifyPropertyChanged dla bindowania
    public partial class MainPage : ContentPage, INotifyPropertyChanged
    {
        // Kolekcja notatek dla CollectionView
        public ObservableCollection<Note> NotesCollection { get; set; } = new ObservableCollection<Note>();

        // Właściwość przechowująca zaznaczoną notatkę, dla bindowania po prawej stronie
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
                    // Zaktualizuj kontrolki Entry, aby umożliwić edycję
                    TitleEntry.Text = value?.Title;
                    ContentEditor.Text = value?.Body;
                    // Ustaw stan edycji (tylko jeśli notatka istnieje)
                    TitleEntry.IsEnabled = value != null && !_isAddingNew;
                    ContentEditor.IsEnabled = value != null || _isAddingNew;
                }
            }
        }

        // Pomocnicza flaga stanu
        private bool _isAddingNew = false;

        private TcpClient _client;
        private NetworkStream _stream;
        private bool _isConnected = false;

        public MainPage()
        {
            InitializeComponent();
            BindingContext = this; // Kontekst bindowania ustawiony na tę stronę
        }

        // --- ZDARZENIA UI ---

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

                // Uruchomienie pętli nasłuchującej w tle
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
            // Resetujemy stan 'nowej notatki' i ustawiamy zaznaczoną notatkę
            _isAddingNew = false;
            var selectedNote = e.CurrentSelection.FirstOrDefault() as Note;
            SelectedNote = selectedNote;
        }

        private void OnNewNoteClicked(object sender, EventArgs e)
        {
            // Resetowanie wszystkich pól i ustawienie stanu dodawania
            _isAddingNew = true;
            SelectedNote = new Note { Title = "Nowa notatka", Body = "", Tags = new List<string> { "draft" }, Version = 1 };
            NotesList.SelectedItem = null; // Odznaczamy cokolwiek było zaznaczone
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

            // Utwórz lub edytuj notatkę
            SelectedNote.Title = TitleEntry.Text;
            SelectedNote.Body = ContentEditor.Text; // Zawsze bierzemy treść z Editora

            // Wysyłamy do serwera
            await SendNoteToSever(SelectedNote);

            // Wychodzimy ze stanu dodawania nowej, jeśli w nim byliśmy
            _isAddingNew = false;
        }

        private async void OnDeleteClicked(object sender, EventArgs e)
        {
            if (!_isConnected) return;

            // Pobieranie tytułu z CommandParameter (jeśli kliknięto przycisk obok listy)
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

            // Tworzymy "stub" do usunięcia
            var noteStub = new Note { Title = titleToDelete };
            string json = JsonSerializer.Serialize(noteStub);

            await Protocol4P.SendFrameAsync(_stream, Protocol4P.TYPE_DELETE, json);
        }

        // --- LOGIKA SIECIOWA I SYNCHRONIZACJA ---

        private async Task SendNoteToSever(Note note)
        {
            // Szyfrujemy treść
            var payload = new Note
            {
                Title = note.Title,
                Created = note.Created ?? DateTime.Now.ToString("s"),
                Encrypted = true,
                Body = CryptoEngine.Encrypt(note.Body), // Wysłana treść musi być zaszyfrowana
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

                    // KLUCZOWE: Cała obsługa UI musi być w Dispatcherze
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
                                // Wysyłamy żądanie o wszystkie dane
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
                    note.Body = CryptoEngine.Decrypt(note.Body); // Odszyfruj treść do wyświetlania
                }

                var existing = NotesCollection.FirstOrDefault(n => n.Title == note.Title);
                if (existing != null)
                {
                    // Aktualizacja istniejącej notatki
                    int idx = NotesCollection.IndexOf(existing);
                    NotesCollection[idx] = note;
                }
                else
                {
                    // Dodanie nowej notatki
                    NotesCollection.Add(note);
                }

                // Jeśli akurat edytowaliśmy/dodawaliśmy tę notatkę, odśwież prawą stronę
                if (SelectedNote != null && SelectedNote.Title == note.Title)
                {
                    SelectedNote = note;
                }
            }
            catch { /* Ignorujemy błędy parsowania */ }
        }

        private void HandleIncomingDelete(string json)
        {
            var noteDel = JsonSerializer.Deserialize<Note>(json);
            var toRemove = NotesCollection.FirstOrDefault(n => n.Title == noteDel.Title);

            if (toRemove != null)
            {
                NotesCollection.Remove(toRemove);
                // Jeśli usunięta notatka była zaznaczona, czyścimy prawy panel
                if (SelectedNote != null && SelectedNote.Title == toRemove.Title)
                {
                    SelectedNote = null;
                }
            }
        }

        // Wymagane przez INotifyPropertyChanged
        public event PropertyChangedEventHandler PropertyChanged;
        protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Smart_Tools.WPF.Modules
{
    /// <summary>Something the user names and keeps in Settings, one row of a NamedListsPanel.</summary>
    public abstract class NamedItem : INotifyPropertyChanged
    {
        private string _name = "";
        private string _warning = "";

        public string Name
        {
            get => _name;
            set
            {
                _name = value ?? "";
                OnPropertyChanged();
            }
        }

        /// <summary>One line about it, shown under the name.</summary>
        [JsonIgnore]
        public abstract string Preview { get; }

        /// <summary>The number at the end of the row ("" = none).</summary>
        [JsonIgnore]
        public abstract string Badge { get; }

        /// <summary>The number is good news: it is drawn green.</summary>
        [JsonIgnore]
        public virtual bool BadgeIsGood => false;

        private bool _shown = true;

        /// <summary>False while the page's search hides it.</summary>
        [JsonIgnore]
        public bool Shown
        {
            get => _shown;
            set
            {
                if (_shown == value) return;
                _shown = value;
                OnPropertyChanged();
            }
        }

        /// <summary>The searched text is in its name or in what it holds.</summary>
        public virtual bool Matches(string text) => Has(Name, text) || Has(Preview, text);

        protected static bool Has(string value, string text) => value.Contains(text, StringComparison.CurrentCultureIgnoreCase);

        /// <summary>What is wrong with it (bad name, nothing in it...). Set by the Settings page.</summary>
        [JsonIgnore]
        public string Warning
        {
            get => _warning;
            set
            {
                if (_warning == value) return;
                _warning = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasWarning));
            }
        }

        [JsonIgnore]
        public bool HasWarning => _warning.Length > 0;

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>A name with values: a file category or a Mock Data list.</summary>
    public abstract class NamedList : NamedItem
    {
        [JsonIgnore]
        public abstract IReadOnlyList<string> ValueList { get; }

        /// <summary>Stores the values (<see cref="ValueList"/> gives them back).</summary>
        public abstract void SetValues(IEnumerable<string> values);

        [JsonIgnore]
        public override string Preview => string.Join(", ", ValueList.Take(12));

        [JsonIgnore]
        public override string Badge => ValueList.Count.ToString();

        public override bool Matches(string text) => Has(Name, text) || ValueList.Any(v => Has(v, text));

        protected void OnValuesChanged([CallerMemberName] string? name = null)
        {
            OnPropertyChanged(name);
            OnPropertyChanged(nameof(ValueList));
            OnPropertyChanged(nameof(Badge));
            OnPropertyChanged(nameof(Preview));
        }
    }
}

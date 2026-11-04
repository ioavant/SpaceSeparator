using System;
using System.ComponentModel;

namespace SpaceSeparator.UI
{
    /// <summary>
    /// One tickable row of a drop-down list: a linked model, or a transfer-grille
    /// family. Raises <see cref="Toggled"/> so the window can refresh the summary
    /// shown on the closed drop-down without watching every check box itself.
    /// </summary>
    internal sealed class CheckItem : INotifyPropertyChanged
    {
        private bool _isChecked;
        private string _detail;

        public CheckItem(string label, string detail, object tag, bool isChecked)
        {
            Label = label;
            _detail = detail;
            Tag = tag;
            _isChecked = isChecked;
        }

        /// <summary>Text on the check box.</summary>
        public string Label { get; private set; }

        /// <summary>Tooltip: where the item comes from, how many there are. Filled
        /// in later for a family name that was only known from the settings until
        /// the model was read.</summary>
        public string Detail
        {
            get { return _detail; }
            set
            {
                if (_detail == value) return;
                _detail = value;
                Raise("Detail");
            }
        }

        /// <summary>Link id, family name — whatever the caller needs back.</summary>
        public object Tag { get; private set; }

        public bool IsChecked
        {
            get { return _isChecked; }
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                Raise("IsChecked");
                EventHandler handler = Toggled;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        public event EventHandler Toggled;
        public event PropertyChangedEventHandler PropertyChanged;

        private void Raise(string property)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(property));
        }
    }
}

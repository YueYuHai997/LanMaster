using System;
using System.ComponentModel;

namespace LanControlWpf
{
    public enum DeviceUpdateStage
    {
        Pending,
        Transferring,
        Installing,
        Succeeded,
        Failed
    }

    public sealed class BatchUpdateItem : INotifyPropertyChanged
    {
        string statusText;
        string detailText;
        DeviceUpdateStage stage;

        public string DeviceId { get; set; }
        public string Username { get; set; }
        public string IP { get; set; }
        public string PreviousVersionText { get; set; }
        public string TargetVersion { get; set; }
        public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;

        public DeviceUpdateStage Stage
        {
            get { return stage; }
            set
            {
                stage = value;
                Raise("Stage");
                Raise("StageColor");
                Raise("IsFinished");
            }
        }

        public string StatusText
        {
            get { return statusText; }
            set { statusText = value; Raise("StatusText"); }
        }

        public string DetailText
        {
            get { return detailText; }
            set { detailText = value; Raise("DetailText"); }
        }

        public bool IsFinished
        {
            get { return stage == DeviceUpdateStage.Succeeded || stage == DeviceUpdateStage.Failed; }
        }

        public string StageColor
        {
            get
            {
                if (stage == DeviceUpdateStage.Succeeded) return "#15803D";
                if (stage == DeviceUpdateStage.Failed) return "#C62828";
                if (stage == DeviceUpdateStage.Installing) return "#D97706";
                return "#3F51B5";
            }
        }

        public string HeaderSummary
        {
            get { return Username + " (" + IP + ")  ·  原版本：" + PreviousVersionText; }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public void Raise(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}

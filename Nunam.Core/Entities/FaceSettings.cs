namespace Nunam.Core.Entities
{
    /// <summary>Whether images are searched for faces; one row. Off until turned on, since faces are personal data.</summary>
    public class FaceSettings : EntityBase
    {
        public bool Enabled { get; set; }
    }
}

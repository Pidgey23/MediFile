namespace MIC1.Models
{
    public class Patient
    {
        public int Id { get; set; }
        public string Nom { get; set; }
        public List<DossierMedical> Dossiers { get; set; } = new List<DossierMedical>();
    }
}

namespace MIC1.Models
{
    public class DossierMedical
    {
        public int Id { get; set; }
        public string Categorie { get; set; }
        public string Contenu { get; set; }
        public DateTime DateCreation { get; set; }
        public string FilePath { get; set; } // Ajouter cette propriété pour stocker le chemin du fichier
    }
}
using MIC1.Models;
using Microsoft.AspNetCore.Mvc;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using iText.Kernel.Pdf;
using iText.Layout;
using iText.Layout.Element;

namespace MIC1.Controllers
{
    public class DossierController : Controller
    {
        private static List<Patient> patients;
        private static readonly string apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY"); private static readonly string apiUrl = "https://api.openai.com/v1/chat/completions";
        private static readonly string basePath = @"C:\MIC\Patient";
        private static readonly string patientsJsonPath = Path.Combine(basePath, "patients.json");

        public DossierController()
        {
            patients ??= ChargerPatientsDepuisJson();
            Directory.CreateDirectory(basePath);
        }

        private void SauvegarderPatientsDansJson()
        {
            try
            {
                string json = JsonConvert.SerializeObject(patients, Formatting.Indented);
                System.IO.File.WriteAllText(patientsJsonPath, json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Erreur lors de la sauvegarde des patients dans {patientsJsonPath} : {ex.Message}");
            }
        }

        private List<Patient> ChargerPatientsDepuisJson()
        {
            try
            {
                if (System.IO.File.Exists(patientsJsonPath))
                {
                    string json = System.IO.File.ReadAllText(patientsJsonPath);
                    return JsonConvert.DeserializeObject<List<Patient>>(json) ?? new List<Patient>();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Erreur lors du chargement des patients depuis {patientsJsonPath} : {ex.Message}");
            }
            return new List<Patient>();
        }

        public IActionResult Index()
        {
            return View();
        }

        [HttpGet]
        public IActionResult Nouveau()
        {
            return View();
        }

        [HttpPost]
        public async Task<IActionResult> Nouveau(string contenu)
        {
            if (string.IsNullOrEmpty(contenu))
            {
                ModelState.AddModelError("", "Le contenu est requis.");
                return View();
            }

            var (segmentsCorriges, nomExtrait) = await TraiterTexteAvecIA(contenu);
            string nomPatient = nomExtrait;

            var patient = patients.FirstOrDefault(p => p.Nom.Equals(nomPatient, StringComparison.OrdinalIgnoreCase));
            if (patient == null)
            {
                int nouvelId = patients.Any() ? patients.Max(p => p.Id) + 1 : 1;
                patient = new Patient { Id = nouvelId, Nom = nomPatient, Dossiers = new List<DossierMedical>() };
                patients.Add(patient);
                CreerDossierPatient(nomPatient);
            }

            foreach (var segment in segmentsCorriges)
            {
                var dossier = new DossierMedical
                {
                    Id = patient.Dossiers.Count + 1,
                    Categorie = segment.Key,
                    Contenu = segment.Value,
                    DateCreation = DateTime.Now
                };
                patient.Dossiers.Add(dossier);
            }

            GenererPdfsParCategorie(patient);
            SauvegarderPatientsDansJson();

            return RedirectToAction("Index");
        }

        private void CreerDossierPatient(string nomPatient)
        {
            string cheminDossierPatient = Path.Combine(basePath, nomPatient);
            if (!Directory.Exists(cheminDossierPatient))
            {
                Directory.CreateDirectory(cheminDossierPatient);
                string[] sousDossiers = { "Imagerie", "Ordonnance", "Compte rendu", "Diagnostic" };
                foreach (var sousDossier in sousDossiers)
                {
                    Directory.CreateDirectory(Path.Combine(cheminDossierPatient, sousDossier));
                }
            }
        }

        private void GenererPdfsParCategorie(Patient patient)
        {
            string cheminDossierPatient = Path.Combine(basePath, patient.Nom);
            var dossiersParCategorie = patient.Dossiers.GroupBy(d => d.Categorie);

            foreach (var groupeCategorie in dossiersParCategorie)
            {
                string categorie = groupeCategorie.Key;
                string cheminDossierCategorie = Path.Combine(cheminDossierPatient, categorie);
                string dateHeureStr = DateTime.Now.ToString("yyyyMMddHHmmss");
                string cheminPdf = Path.Combine(cheminDossierCategorie, $"{categorie}-{dateHeureStr}.pdf");

                if (!Directory.Exists(cheminDossierCategorie))
                {
                    Directory.CreateDirectory(cheminDossierCategorie);
                }

                try
                {
                    using PdfWriter writer = new PdfWriter(cheminPdf);
                    using PdfDocument pdf = new PdfDocument(writer);
                    using Document document = new Document(pdf);

                    document.Add(new Paragraph($"Dossier {categorie} de {patient.Nom}").SetFontSize(16));

                    foreach (var dossier in groupeCategorie)
                    {
                        document.Add(new Paragraph($"\nContenu : {dossier.Contenu}").SetFontSize(12));
                        document.Add(new Paragraph($"Date : {dossier.DateCreation:dd/MM/yyyy}"));
                        dossier.FilePath = cheminPdf;
                    }
                }
                catch (Exception ex)
                {
                    string messageErreur = $"Erreur lors de la génération du PDF pour {categorie} dans {cheminPdf} : {ex.Message}\nStackTrace: {ex.StackTrace}";
                    Console.WriteLine(messageErreur);
                    throw new Exception(messageErreur, ex);
                }
            }
        }

        private async Task<(Dictionary<string, string> segmentsCorriges, string nomExtrait)> TraiterTexteAvecIA(string texteEntree)
        {
            using HttpClient client = new HttpClient();
            client.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");

            var corpsRequete = new
            {
                model = "gpt-4",
                messages = new[]
                {
                    new {
                        role = "system",
                        content = "Tu es un assistant médical chargé de transformer un compte-rendu médical textuel en un JSON structuré. Ta tâche est de : " +
                                  "1. Corriger les fautes de frappe et restructurer le texte en bon français si nécessaire. " +
                                  "2. Extraire les informations suivantes et les organiser dans un JSON avec les clés exactes ci-dessous : " +
                                  "- 'nom_patient' : Nom complet du patient (prénom + nom). " +
                                  "- 'date_consultation' : Date de la consultation (format JJ/MM/AAAA). " +
                                  "- 'motif_consultation' : Motif de la visite. " +
                                  "- 'antecedents_medicaux' : Antécédents médicaux (si absent, retourner 'Aucun'). " +
                                  "- 'traitements_en_cours' : Traitements actuels (si absent, retourner 'Aucun'). " +
                                  "- 'allergies_connues' : Allergies (si absent, retourner 'Aucune'). " +
                                  "- 'examen_clinique' : Détails de l'examen clinique (conserver les retours à la ligne avec \\n, si absent, retourner 'Aucun'). " +
                                  "- 'hypothese_diagnostique' : Hypothèse diagnostique (si absent, retourner 'Aucune'). " +
                                  "- 'examens_complementaires' : Examens prescrits (conserver les retours à la ligne avec \\n, si absent, retourner 'Aucun'). " +
                                  "- 'conduite_a_tenir' : Instructions médicales (conserver les retours à la ligne avec \\n, si absent, retourner 'Aucune'). " +
                                  "- 'conseils_patient' : Conseils donnés au patient (conserver les retours à la ligne avec \\n, si absent, retourner 'Aucun'). " +
                                  "- 'nom_medecin' : Nom du médecin (si absent, retourner 'Aucun'). " +
                                  "- 'specialite_medecin' : Spécialité du médecin (si absent, retourner 'Aucune'). " +
                                  "3. Si une information est manquante ou non précisée dans le texte, utilise 'Aucun' pour les termes masculins et 'Aucune' pour les termes féminins. " +
                                  "4. Retourne uniquement le JSON au format texte, sans texte supplémentaire ni balises markdown."
                    },
                    new { role = "user", content = texteEntree }
                }
            };

            string requeteJson = JsonConvert.SerializeObject(corpsRequete);
            HttpContent contenu = new StringContent(requeteJson, Encoding.UTF8, "application/json");
            HttpResponseMessage reponse = await client.PostAsync(apiUrl, contenu);

            if (!reponse.IsSuccessStatusCode)
            {
                return (new Dictionary<string, string> { { "Erreur", $"Erreur : {reponse.StatusCode}" } }, "Inconnu");
            }

            string reponseJson = await reponse.Content.ReadAsStringAsync();
            dynamic resultat = JsonConvert.DeserializeObject(reponseJson);
            string texteReponse = resultat.choices[0].message.content;

            var resultatParse = JsonConvert.DeserializeObject<Dictionary<string, string>>(texteReponse);
            string nomPatient = resultatParse["nom_patient"];

            var segments = new Dictionary<string, string>
            {
                { "Ordonnance", resultatParse["conduite_a_tenir"] },
                { "Compte rendu", resultatParse["examen_clinique"] },
                { "Imagerie", resultatParse["examens_complementaires"] },
                { "Diagnostic", resultatParse["hypothese_diagnostique"] }
            };

            return (segments, nomPatient);
        }

        [HttpGet]
        public IActionResult Rechercher()
        {
            return View(patients);
        }

        [HttpGet]
        public IActionResult AfficherDossiers(int patientId, string categorie = null)
        {
            var patient = patients.FirstOrDefault(p => p.Id == patientId);
            if (patient == null)
            {
                return NotFound();
            }

            ViewBag.CategorieSelectionnee = categorie;
            return View(patient);
        }

        [HttpGet]
        public IActionResult EnregistrerDossier()
        {
            Console.WriteLine("Bonjour sans signature");
            ViewBag.Categories = new List<string> { "Consultation", "Examen", "Ordonnance" };
            return View();
        }

        [HttpPost]
        public async Task<IActionResult> EnregistrerDossier(string contenu, string categorie, IFormFile fichierAudio)
        {
            Console.WriteLine("Bonjour avec signature");
            if (string.IsNullOrWhiteSpace(contenu) && (fichierAudio == null || fichierAudio.Length == 0))
            {
                ModelState.AddModelError("", "Veuillez ajouter du texte ou un fichier audio.");
                ViewBag.Categories = new List<string> { "Consultation", "Examen", "Ordonnance" };
                return View();
            }

            Dictionary<string, string> segmentsCorriges = null;
            string nomPatient = null;
            string compteRenduAudio = null;

            if (!string.IsNullOrWhiteSpace(contenu))
            {
                var (segments, nomExtrait) = await TraiterTexteAvecIA(contenu);
                segmentsCorriges = segments;
                nomPatient = nomExtrait;
            }

            if (fichierAudio != null && fichierAudio.Length > 0)
            {
                string repertoireTelechargements = Path.Combine("wwwroot", "uploads");
                if (!Directory.Exists(repertoireTelechargements))
                {
                    Directory.CreateDirectory(repertoireTelechargements);
                }
                string cheminFichier = Path.Combine(repertoireTelechargements, fichierAudio.FileName);
                using (var flux = new FileStream(cheminFichier, FileMode.Create))
                {
                    await fichierAudio.CopyToAsync(flux);
                }

                var (compteRendu, nomExtraitAudio) = await TranscrireAudio(cheminFichier);
                compteRenduAudio = compteRendu;
                nomPatient = nomExtraitAudio;

                if (compteRenduAudio.StartsWith("Erreur"))
                {
                    ViewBag.ErreurTranscription = compteRenduAudio;
                    ViewBag.Categories = new List<string> { "Consultation", "Examen", "Ordonnance" };
                    return View();
                }

                ViewBag.SourceTranscription = "Transcription automatique par IA";
            }

            var patient = patients.FirstOrDefault(p => p.Nom.Equals(nomPatient, StringComparison.OrdinalIgnoreCase));
            if (patient == null)
            {
                int nouvelId = patients.Any() ? patients.Max(p => p.Id) + 1 : 1;
                patient = new Patient { Id = nouvelId, Nom = nomPatient, Dossiers = new List<DossierMedical>() };
                patients.Add(patient);
                if (fichierAudio != null && fichierAudio.Length > 0)
                {
                    CreerDossierPatientAudio(nomPatient); // Crée uniquement "Compte rendu" pour l'audio
                }
                else
                {
                    CreerDossierPatient(nomPatient); // Crée les 4 sous-dossiers pour le texte
                }
            }

            if (fichierAudio != null && fichierAudio.Length > 0 && compteRenduAudio != null)
            {
                var dossier = new DossierMedical
                {
                    Id = patient.Dossiers.Count + 1,
                    Categorie = "Compte rendu",
                    Contenu = compteRenduAudio,
                    DateCreation = DateTime.Now
                };
                patient.Dossiers.Add(dossier);
                GenererPdfAudio(patient, dossier); // Méthode spécifique pour l'audio
            }
            else if (segmentsCorriges != null)
            {
                foreach (var segment in segmentsCorriges)
                {
                    var dossier = new DossierMedical
                    {
                        Id = patient.Dossiers.Count + 1,
                        Categorie = segment.Key,
                        Contenu = segment.Value,
                        DateCreation = DateTime.Now
                    };
                    patient.Dossiers.Add(dossier);
                }
                GenererPdfsParCategorie(patient);
            }

            SauvegarderPatientsDansJson();

            ViewBag.Message = "Dossier traité avec succès.";
            ViewBag.Categories = new List<string> { "Consultation", "Examen", "Ordonnance" };
            return RedirectToAction("Index");
        }

        // Crée uniquement le sous-dossier "Compte rendu" pour l'audio
        private void CreerDossierPatientAudio(string nomPatient)
        {
            string cheminDossierPatient = Path.Combine(basePath, nomPatient);
            if (!Directory.Exists(cheminDossierPatient))
            {
                Directory.CreateDirectory(cheminDossierPatient);
                Directory.CreateDirectory(Path.Combine(cheminDossierPatient, "Compte rendu"));
            }
        }

        // Génère un PDF spécifique pour l'audio dans "Compte rendu" uniquement
        private void GenererPdfAudio(Patient patient, DossierMedical dossier)
        {
            string cheminDossierPatient = Path.Combine(basePath, patient.Nom);
            string cheminDossierCompteRendu = Path.Combine(cheminDossierPatient, "Compte rendu");
            string dateHeureStr = DateTime.Now.ToString("yyyyMMddHHmmss");
            string cheminPdf = Path.Combine(cheminDossierCompteRendu, $"Compte rendu-{dateHeureStr}.pdf");

            if (!Directory.Exists(cheminDossierCompteRendu))
            {
                Directory.CreateDirectory(cheminDossierCompteRendu);
            }

            try
            {
                using PdfWriter writer = new PdfWriter(cheminPdf);
                using PdfDocument pdf = new PdfDocument(writer);
                using Document document = new Document(pdf);

                document.Add(new Paragraph($"Dossier Compte rendu de {patient.Nom}").SetFontSize(16));
                document.Add(new Paragraph($"\nContenu : {dossier.Contenu}").SetFontSize(12));
                document.Add(new Paragraph($"Date : {dossier.DateCreation:dd/MM/yyyy}"));

                dossier.FilePath = cheminPdf;
            }
            catch (Exception ex)
            {
                string messageErreur = $"Erreur lors de la génération du PDF audio dans {cheminPdf} : {ex.Message}\nStackTrace: {ex.StackTrace}";
                Console.WriteLine(messageErreur);
                throw new Exception(messageErreur, ex);
            }
        }

        private async Task<(string compteRendu, string nomExtrait)> TranscrireAudio(string cheminFichier)
        {
            if (!System.IO.File.Exists(cheminFichier))
            {
                return ("Erreur : Le fichier audio n'existe pas.", "Inconnu");
            }

            try
            {
                using var httpClient = new HttpClient();
                httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");

                // Étape 1 : Transcription avec Whisper
                using var fluxFichier = new FileStream(cheminFichier, FileMode.Open);
                var contenuFichier = new StreamContent(fluxFichier);
                contenuFichier.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");

                using var donneesFormulaire = new MultipartFormDataContent();
                donneesFormulaire.Add(contenuFichier, "file", Path.GetFileName(cheminFichier));
                donneesFormulaire.Add(new StringContent("transcribe"), "task");
                donneesFormulaire.Add(new StringContent("fr"), "language");
                donneesFormulaire.Add(new StringContent("verbose_json"), "response_format");

                var reponseTranscription = await httpClient.PostAsync("https://api.openai.com/v1/audio/transcriptions", donneesFormulaire);
                if (!reponseTranscription.IsSuccessStatusCode)
                {
                    string contenuErreur = await reponseTranscription.Content.ReadAsStringAsync();
                    Console.WriteLine($"Erreur de transcription : {contenuErreur}");
                    return ($"Erreur lors de la transcription : {reponseTranscription.StatusCode}", "Inconnu");
                }

                var jsonReponse = await reponseTranscription.Content.ReadAsStringAsync();
                using var doc = System.Text.Json.JsonDocument.Parse(jsonReponse);
                string texteTranscrit = doc.RootElement.GetProperty("text").GetString();

                // Étape 2 : Création d'un petit compte-rendu explicatif
                var corpsRequete = new
                {
                    model = "gpt-4",
                    messages = new[]
                    {
                        new
                        {
                            role = "system",
                            content = "Tu es un assistant médical chargé de transformer un texte transcrit d'un audio en un petit compte-rendu explicatif concis. Ta tâche est de : " +
                                      "1. Identifier le nom du patient (prénom + nom). " +
                                      "2. Résumer brièvement et en français correct ce qui a été dit dans l'audio, en incluant les informations clés (ex. : motif de consultation, observations, etc.). " +
                                      "3. Retourner un JSON avec deux clés : " +
                                      "- 'nom_patient' : Nom complet du patient (si non clair, utilise 'Patient inconnu'). " +
                                      "- 'compte_rendu' : Texte explicatif concis (2-3 phrases maximum). " +
                                      "4. Retourne uniquement le JSON au format texte, sans texte supplémentaire ni balises markdown."
                        },
                        new { role = "user", content = texteTranscrit }
                    }
                };

                string requeteJson = JsonConvert.SerializeObject(corpsRequete);
                HttpContent contenuRequete = new StringContent(requeteJson, Encoding.UTF8, "application/json");
                HttpResponseMessage reponse = await httpClient.PostAsync(apiUrl, contenuRequete);

                if (!reponse.IsSuccessStatusCode)
                {
                    return ($"Erreur lors du traitement : {reponse.StatusCode}", "Inconnu");
                }

                string texteReponseJson = await reponse.Content.ReadAsStringAsync();
                dynamic resultat = JsonConvert.DeserializeObject(texteReponseJson);
                string texteReponse = resultat.choices[0].message.content;

                var resultatParse = JsonConvert.DeserializeObject<Dictionary<string, string>>(texteReponse);
                string nomPatient = resultatParse["nom_patient"];
                string compteRendu = resultatParse["compte_rendu"];

                return (compteRendu, nomPatient);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Exception lors de la transcription ou du traitement : {ex.Message}");
                return ($"Erreur : {ex.Message}", "Inconnu");
            }
        }
    }
}


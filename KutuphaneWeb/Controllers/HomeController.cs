using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;

namespace KutuphaneWeb.Controllers
{
    public class HomeController : Controller
    {
        private readonly string _connStr;

        public HomeController(IConfiguration config)
        {
            _connStr = config.GetConnectionString("KutuphaneConnection")!;
        }

        // 1. Ana Sayfa: Müsait Kitaplar (View 1) + Yorumlar + Aktif Ödünçler
        public IActionResult Index()
        {
            var dt = new DataTable();
            var yorumListesi = new List<dynamic>();
            var oduncListesi = new List<dynamic>();

            using (var conn = new SqlConnection(_connStr))
            {
                // 1. Müsait kitapları çek
                var cmd = new SqlCommand("SELECT * FROM vw_MusaitKitaplar", conn);
                var da = new SqlDataAdapter(cmd);
                da.Fill(dt);

                // 2. Yorumları KitapId ve UyeId ile birlikte çek
                conn.Open();
                var yorumCmd = new SqlCommand(@"
                    SELECT y.kitap_id, y.uye_id, k.kitap_adi, u.ad + ' ' + u.soyad AS uye_ad, y.yorum_metni, y.puan, y.yorum_tarihi
                    FROM Yorumlar y
                    INNER JOIN Kitaplar k ON y.kitap_id = k.kitap_id
                    INNER JOIN Uyeler u ON y.uye_id = u.uye_id
                    ORDER BY y.yorum_tarihi DESC", conn);

                using (var yr = yorumCmd.ExecuteReader())
                {
                    while (yr.Read())
                    {
                        yorumListesi.Add(new
                        {
                            KitapId = yr.GetInt32(0),
                            UyeId = yr.GetInt32(1),
                            KitapAdi = yr.GetString(2),
                            UyeAd = yr.GetString(3),
                            Yorum = yr.GetString(4),
                            Puan = yr.GetInt32(5),
                            Tarih = yr.GetDateTime(6).ToString("dd.MM.yyyy HH:mm")
                        });
                    }
                }

                // 3. Giriş yapmış üyenin ödünç aldığı kitapları ve kalan süreyi çek (14 Gün)
                var uyeId = HttpContext.Session.GetInt32("UyeId");
                if (uyeId != null)
                {
                    var oduncCmd = new SqlCommand(@"
                        SELECT k.kitap_adi, o.odunc_tarihi, 
                               DATEADD(day, 14, o.odunc_tarihi) AS son_teslim,
                               DATEDIFF(day, GETDATE(), DATEADD(day, 14, o.odunc_tarihi)) AS kalan_gun
                        FROM Odunc_Alma o
                        INNER JOIN Kitaplar k ON o.kitap_id = k.kitap_id
                        WHERE o.uye_id = @u AND o.teslim_durumu = 'Oduncte'
                        ORDER BY o.odunc_tarihi DESC", conn);
                    oduncCmd.Parameters.AddWithValue("@u", uyeId);

                    using (var or = oduncCmd.ExecuteReader())
                    {
                        while (or.Read())
                        {
                            oduncListesi.Add(new
                            {
                                KitapAdi = or.GetString(0),
                                OduncTarihi = or.GetDateTime(1).ToString("dd.MM.yyyy"),
                                SonTeslim = or.GetDateTime(2).ToString("dd.MM.yyyy"),
                                KalanGun = or.GetInt32(3)
                            });
                        }
                    }
                }
            }

            ViewBag.Yorumlar = yorumListesi;
            ViewBag.Oduncler = oduncListesi;
            return View(dt);
        }

        // 2. Giriş Sayfası
        [HttpGet]
        public IActionResult Login() => View();

        [HttpPost]
        public IActionResult Login(string email, string sifre)
        {
            using (var conn = new SqlConnection(_connStr))
            {
                conn.Open();
                var cmd = new SqlCommand("SELECT uye_id, ad, soyad FROM Uyeler WHERE email=@e AND sifre=@s", conn);
                cmd.Parameters.AddWithValue("@e", email);
                cmd.Parameters.AddWithValue("@s", sifre);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    HttpContext.Session.SetInt32("UyeId", reader.GetInt32(0));
                    HttpContext.Session.SetString("AdSoyad", reader.GetString(1) + " " + reader.GetString(2));
                    HttpContext.Session.SetString("Email", email);
                    return RedirectToAction("Index");
                }
            }
            ViewBag.Hata = "Hatalı e-posta veya şifre!";
            return View();
        }

        // Kayıt Ol Sayfası
        [HttpGet]
        public IActionResult Register() => View();

        [HttpPost]
        public IActionResult Register(string ad, string soyad, string email, string sifre, string telefon)
        {
            try
            {
                using (var conn = new SqlConnection(_connStr))
                {
                    conn.Open();
                    var cmd = new SqlCommand(
                        "INSERT INTO Uyeler (ad, soyad, email, sifre, telefon, kayit_tarihi) VALUES (@ad, @soyad, @e, @s, @t, GETDATE())", conn);
                    cmd.Parameters.AddWithValue("@ad", ad);
                    cmd.Parameters.AddWithValue("@soyad", soyad);
                    cmd.Parameters.AddWithValue("@e", email);
                    cmd.Parameters.AddWithValue("@s", sifre);
                    cmd.Parameters.AddWithValue("@t", string.IsNullOrWhiteSpace(telefon) ? DBNull.Value : telefon);
                    cmd.ExecuteNonQuery();
                }
                TempData["Mesaj"] = "Kayıt başarılı! Şimdi giriş yapabilirsiniz.";
                return RedirectToAction("Login");
            }
            catch (SqlException ex)
            {
                if (ex.Number == 2627 || ex.Number == 2601) // Aynı e-posta varsa
                    ViewBag.Hata = "Bu e-posta adresi zaten kayıtlı!";
                else
                    ViewBag.Hata = "Hata: " + ex.Message;
                return View();
            }
        }

        public IActionResult Logout()
        {
            HttpContext.Session.Clear();
            return RedirectToAction("Index");
        }

        // 3. Kitap Ödünç Al (Geciken kitap varsa otomatik engeller + 1 e-posta 1 kez alabilir)
        [HttpPost]
        public IActionResult OduncAl(int kitapId)
        {
            var uyeId = HttpContext.Session.GetInt32("UyeId");
            if (uyeId == null) return RedirectToAction("Login");

            try
            {
                using (var conn = new SqlConnection(_connStr))
                {
                    conn.Open();

                    // 1. Önce üyenin gecikmiş (14 günü geçmiş) kitabı var mı kontrol et, varsa otomatik engelle
                    var gecikmeKontrol = new SqlCommand(@"
                        IF EXISTS (
                            SELECT 1 FROM Odunc_Alma 
                            WHERE uye_id = @u 
                              AND teslim_durumu = 'Oduncte' 
                              AND DATEDIFF(day, odunc_tarihi, GETDATE()) > 14
                        )
                        BEGIN
                            UPDATE Uyeler SET engelli_mi = 1 WHERE uye_id = @u;
                        END", conn);
                    gecikmeKontrol.Parameters.AddWithValue("@u", uyeId);
                    gecikmeKontrol.ExecuteNonQuery();

                    // 2. Üye engelli mi kontrol et
                    var engelCmd = new SqlCommand("SELECT engelli_mi FROM Uyeler WHERE uye_id = @u", conn);
                    engelCmd.Parameters.AddWithValue("@u", uyeId);
                    bool engelliMi = Convert.ToBoolean(engelCmd.ExecuteScalar());

                    if (engelliMi)
                    {
                        TempData["Hata"] = "Hesabınız gecikmiş kitap teslimi nedeniyle ENGELLENDİ! Yeni kitap ödünç alamazsınız. Lütfen Admin ile iletişime geçin.";
                        return RedirectToAction("Index");
                    }

                    // 3. Bu üye bu kitabı daha önce ödünç almış mı kontrol et
                    var kontrolCmd = new SqlCommand(
                        "SELECT COUNT(*) FROM Odunc_Alma WHERE uye_id = @u AND kitap_id = @k", conn);
                    kontrolCmd.Parameters.AddWithValue("@u", uyeId);
                    kontrolCmd.Parameters.AddWithValue("@k", kitapId);

                    int dahaOnceAlmisMi = (int)kontrolCmd.ExecuteScalar();
                    if (dahaOnceAlmisMi > 0)
                    {
                        TempData["Hata"] = "Bu kitabı zaten ödünç aldınız! Her e-posta bir kitabı sadece 1 kez ödünç alabilir.";
                        return RedirectToAction("Index");
                    }

                    // 4. Sorun yoksa ödünç ver (Trigger ile stok düşer)
                    var cmd = new SqlCommand(
                        "INSERT INTO Odunc_Alma (uye_id, kitap_id, odunc_tarihi, teslim_durumu) VALUES (@u, @k, CAST(GETDATE() AS date), 'Oduncte')", conn);
                    cmd.Parameters.AddWithValue("@u", uyeId);
                    cmd.Parameters.AddWithValue("@k", kitapId);
                    cmd.ExecuteNonQuery();
                }

                TempData["Mesaj"] = "Kitap başarıyla ödünç alındı! (Trigger ile stok güncellendi)";
            }
            catch (SqlException ex)
            {
                TempData["Hata"] = "İşlem sırasında hata: " + ex.Message;
            }

            return RedirectToAction("Index");
        }

        // 4. Yorum & Puan Ekle (Varsa günceller, yoksa yeni ekler - Trigger çalışır!)
        [HttpPost]
        public IActionResult YorumEkle(int kitapId, string yorum, int puan)
        {
            var uyeId = HttpContext.Session.GetInt32("UyeId");
            if (uyeId == null) return RedirectToAction("Login");

            try
            {
                using (var conn = new SqlConnection(_connStr))
                {
                    conn.Open();
                    var sql = @"
                        IF EXISTS (SELECT 1 FROM Yorumlar WHERE kitap_id = @k AND uye_id = @u)
                            UPDATE Yorumlar 
                            SET yorum_metni = @y, puan = @p, yorum_tarihi = GETDATE()
                            WHERE kitap_id = @k AND uye_id = @u;
                        ELSE
                            INSERT INTO Yorumlar (kitap_id, uye_id, yorum_metni, puan) 
                            VALUES (@k, @u, @y, @p);";

                    var cmd = new SqlCommand(sql, conn);
                    cmd.Parameters.AddWithValue("@k", kitapId);
                    cmd.Parameters.AddWithValue("@u", uyeId);
                    cmd.Parameters.AddWithValue("@y", yorum);
                    cmd.Parameters.AddWithValue("@p", puan);
                    cmd.ExecuteNonQuery();
                }

                TempData["Mesaj"] = "Yorumunuz kaydedildi / güncellendi! (Trigger ile ortalama puan yenilendi)";
            }
            catch (SqlException ex)
            {
                TempData["Hata"] = "Bir hata oluştu: " + ex.Message;
            }

            return RedirectToAction("Index");
        }

        // 5. Yorum Silme (Sadece giriş yapan üye kendi yorumunu silebilir)
        [HttpPost]
        public IActionResult YorumSil(int kitapId)
        {
            var uyeId = HttpContext.Session.GetInt32("UyeId");
            if (uyeId == null) return RedirectToAction("Login");

            try
            {
                using (var conn = new SqlConnection(_connStr))
                {
                    conn.Open();
                    var cmd = new SqlCommand(
                        "DELETE FROM Yorumlar WHERE kitap_id = @k AND uye_id = @u", conn);
                    cmd.Parameters.AddWithValue("@k", kitapId);
                    cmd.Parameters.AddWithValue("@u", uyeId);
                    cmd.ExecuteNonQuery();
                }

                TempData["Mesaj"] = "Yorumunuz silindi.";
            }
            catch (SqlException ex)
            {
                TempData["Hata"] = "Silme sırasında bir hata oluştu: " + ex.Message;
            }

            return RedirectToAction("Index");
        }

        // 6. Raporlar Sayfası (View 2 + Aggregate)
        public IActionResult Raporlar()
        {
            var dt = new DataTable();
            using (var conn = new SqlConnection(_connStr))
            {
                var cmd = new SqlCommand("SELECT * FROM vw_KategoriYorumOzeti", conn);
                var da = new SqlDataAdapter(cmd);
                da.Fill(dt);
            }
            return View(dt);
        }

        // Admin kontrolü için yardımcı metot
        private bool AdminMi()
        {
            return HttpContext.Session.GetString("Email") == "admin@kutuphane.com";
        }

        // 7. Admin Paneli Sayfası
        [HttpGet]
        public IActionResult Admin()
        {
            if (!AdminMi())
            {
                TempData["Hata"] = "Bu sayfaya sadece Admin erişebilir!";
                return RedirectToAction("Index");
            }

            var kitaplar = new DataTable();
            var oduncler = new DataTable();
            var kategoriler = new DataTable();
            var engelliler = new DataTable();
            var tumUyeler = new DataTable();

            try
            {
                using (var conn = new SqlConnection(_connStr))
                {
                    conn.Open();

                    // 1. Admin paneli her açıldığında 14 günü geçen üyeleri otomatik engelle
                    var autoBlockCmd = new SqlCommand(@"
                        UPDATE Uyeler 
                        SET engelli_mi = 1 
                        WHERE uye_id IN (
                            SELECT DISTINCT uye_id 
                            FROM Odunc_Alma 
                            WHERE teslim_durumu = 'Oduncte' 
                              AND DATEDIFF(day, odunc_tarihi, GETDATE()) > 14
                        )", conn);
                    autoBlockCmd.ExecuteNonQuery();

                    // 2. Kitapları çek
                    using (var da1 = new SqlDataAdapter(
                        "SELECT k.kitap_id, k.kitap_adi, k.yazar, k.stok_adedi, k.durum, k.ortalama_puan, c.kategori_adi " +
                        "FROM Kitaplar k LEFT JOIN Kategoriler c ON k.kategori_id = c.kategori_id", conn))
                    {
                        da1.Fill(kitaplar);
                    }

                    // 3. Ödünçteki kitapları çek
                    using (var da2 = new SqlDataAdapter(@"
                        SELECT o.odunc_id, u.ad + ' ' + u.soyad AS uye_ad, k.kitap_adi, 
                               o.odunc_tarihi, o.teslim_durumu
                        FROM Odunc_Alma o
                        INNER JOIN Uyeler u ON o.uye_id = u.uye_id
                        INNER JOIN Kitaplar k ON o.kitap_id = k.kitap_id
                        WHERE o.teslim_durumu = 'Oduncte'
                        ORDER BY o.odunc_tarihi DESC", conn))
                    {
                        da2.Fill(oduncler);
                    }

                    // 4. Kategorileri çek
                    using (var da3 = new SqlDataAdapter("SELECT kategori_id, kategori_adi FROM Kategoriler", conn))
                    {
                        da3.Fill(kategoriler);
                    }

                    // 5. Engelli üyeleri çek
                    using (var da4 = new SqlDataAdapter(
                        "SELECT uye_id, ad + ' ' + soyad AS uye_ad, email, telefon FROM Uyeler WHERE engelli_mi = 1", conn))
                    {
                        da4.Fill(engelliler);
                    }

                    // 6. Tüm üyeleri çek (manuel engelleme için)
                    using (var da5 = new SqlDataAdapter(
                        "SELECT uye_id, ad + ' ' + soyad AS uye_ad, email, telefon, engelli_mi FROM Uyeler WHERE email <> 'admin@kutuphane.com'", conn))
                    {
                        da5.Fill(tumUyeler);
                    }
                }
            }
            catch (Exception ex)
            {
                TempData["Hata"] = "Veritabanı hatası: " + ex.Message;
            }

            ViewBag.Oduncler = oduncler;
            ViewBag.Kategoriler = kategoriler;
            ViewBag.Engelliler = engelliler;
            ViewBag.TumUyeler = tumUyeler;
            return View(kitaplar);
        }

        // Admin: Yeni Kitap Ekle
        [HttpPost]
        public IActionResult KitapEkle(string kitapAdi, string yazar, int kategoriId, int stokAdedi)
        {
            if (!AdminMi()) return RedirectToAction("Index");

            try
            {
                using (var conn = new SqlConnection(_connStr))
                {
                    conn.Open();
                    var cmd = new SqlCommand(
                        "INSERT INTO Kitaplar (kitap_adi, yazar, kategori_id, stok_adedi, durum, ortalama_puan) " +
                        "VALUES (@ad, @y, @kat, @stok, 'Musait', 0)", conn);
                    cmd.Parameters.AddWithValue("@ad", kitapAdi);
                    cmd.Parameters.AddWithValue("@y", yazar);
                    cmd.Parameters.AddWithValue("@kat", kategoriId);
                    cmd.Parameters.AddWithValue("@stok", stokAdedi);
                    cmd.ExecuteNonQuery();
                }
                TempData["Mesaj"] = "Yeni kitap başarıyla eklendi!";
            }
            catch (SqlException ex)
            {
                TempData["Hata"] = "Hata: " + ex.Message;
            }

            return RedirectToAction("Admin");
        }

        // Admin: Stok Güncelle
        [HttpPost]
        public IActionResult StokGuncelle(int kitapId, int yeniStok)
        {
            if (!AdminMi()) return RedirectToAction("Index");

            using (var conn = new SqlConnection(_connStr))
            {
                conn.Open();
                var durum = yeniStok > 0 ? "Musait" : "Tükendi";
                var cmd = new SqlCommand(
                    "UPDATE Kitaplar SET stok_adedi = @s, durum = @d WHERE kitap_id = @id", conn);
                cmd.Parameters.AddWithValue("@s", yeniStok);
                cmd.Parameters.AddWithValue("@d", durum);
                cmd.Parameters.AddWithValue("@id", kitapId);
                cmd.ExecuteNonQuery();
            }

            TempData["Mesaj"] = "Stok güncellendi.";
            return RedirectToAction("Admin");
        }

        // Admin: Kitap Sil
        [HttpPost]
        public IActionResult KitapSil(int kitapId)
        {
            if (!AdminMi()) return RedirectToAction("Index");

            try
            {
                using (var conn = new SqlConnection(_connStr))
                {
                    conn.Open();
                    var cmd = new SqlCommand("DELETE FROM Kitaplar WHERE kitap_id = @id", conn);
                    cmd.Parameters.AddWithValue("@id", kitapId);
                    cmd.ExecuteNonQuery();
                }
                TempData["Mesaj"] = "Kitap silindi.";
            }
            catch (SqlException)
            {
                TempData["Hata"] = "Bu kitap ödünç veya yorum tablosunda kayıtlı olduğu için silinemiyor.";
            }

            return RedirectToAction("Admin");
        }

        // Admin: Kitap İade Al
        [HttpPost]
        public IActionResult IadeAl(int oduncId)
        {
            if (!AdminMi()) return RedirectToAction("Index");

            using (var conn = new SqlConnection(_connStr))
            {
                conn.Open();
                var cmd = new SqlCommand(
                    "UPDATE Odunc_Alma SET teslim_durumu = 'Iade Edildi', iade_tarihi = CAST(GETDATE() AS date) WHERE odunc_id = @id", conn);
                cmd.Parameters.AddWithValue("@id", oduncId);
                cmd.ExecuteNonQuery();
            }

            TempData["Mesaj"] = "Kitap iade alındı!";
            return RedirectToAction("Admin");
        }

        // Admin: Üyenin Engelini Kaldır (AJAX destekli)
        [HttpPost]
        public IActionResult EngelKaldir(int uyeId)
        {
            if (!AdminMi()) return Unauthorized();

            using (var conn = new SqlConnection(_connStr))
            {
                conn.Open();
                var cmd = new SqlCommand("UPDATE Uyeler SET engelli_mi = 0 WHERE uye_id = @id", conn);
                cmd.Parameters.AddWithValue("@id", uyeId);
                cmd.ExecuteNonQuery();
            }

            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
                return Json(new { success = true, engelli = false });

            TempData["Mesaj"] = "Üyenin engeli kaldırıldı.";
            return RedirectToAction("Admin", null, "uyeler");
        }

        // Admin: Üyeyi Manuel Engelle (AJAX destekli)
        [HttpPost]
        public IActionResult UyeEngelle(int uyeId)
        {
            if (!AdminMi()) return Unauthorized();

            using (var conn = new SqlConnection(_connStr))
            {
                conn.Open();
                var cmd = new SqlCommand("UPDATE Uyeler SET engelli_mi = 1 WHERE uye_id = @id", conn);
                cmd.Parameters.AddWithValue("@id", uyeId);
                cmd.ExecuteNonQuery();
            }

            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
                return Json(new { success = true, engelli = true });

            TempData["Mesaj"] = "Üye engellendi.";
            return RedirectToAction("Admin", null, "uyeler");
        }
    }
}
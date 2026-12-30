# Kütüphane Kitap Ödünç Sistemi (KutuphaneWeb)

ASP.NET Core MVC ve Microsoft SQL Server kullanılarak geliştirilmiş, ilişkisel veri tabanı mimarisine, tetikleyicilere (Trigger), görünümlere (View) ve rol tabanlı yönetim paneline sahip kütüphane yönetim uygulaması.

## Özellikler
- **Üye İşlemleri:** Kayıt olma, giriş yapma ve oturum (Session) yönetimi.
- **Kitap Ödünç Alma:** Müsait kitapları görüntüleme (`vw_MusaitKitaplar`), ödünç alma (Trigger ile otomatik stok düşüşü) ve 14 günlük teslim süresi takibi.
- **Otomatik & Manuel Engelleme:** 14 günü geçen teslimatlarda otomatik engelleme; Admin panelinden tek tıkla manuel engelleme/engel kaldırma.
- **Canlı Arama ve AJAX:** Admin panelinde Türkçe karakter duyarlı anlık üye arama ve sayfa yenilenmeden eşzamanlı tablo güncelleme (`fetch` API).
- **Yorum ve Puanlama:** Kitaplara yorum/puan ekleme, güncelleme ve silme (Trigger ile otomatik ortalama puan hesaplama).
- **Raporlama:** Kategori bazlı yorum ve puan özeti (`vw_KategoriYorumOzeti`).

## Kullanılan Teknolojiler
- **Backend:** ASP.NET Core MVC, C#, Microsoft.Data.SqlClient
- **Veri Tabanı:** Microsoft SQL Server (SSMS / LocalDB)
- **Frontend:** Razor Views, HTML5, CSS3, Bootstrap, JavaScript (AJAX / Fetch API)

## Kurulum
1. Repoyu bilgisayarınıza klonlayın:
   ```bash
   git clone [https://github.com/berkay0polat/KutuphaneWeb.git](https://github.com/berkay0polat/KutuphaneWeb.git)

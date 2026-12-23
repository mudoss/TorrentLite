using System;
using System.Collections.Generic;
using System.Globalization;

namespace TorrentLite
{
    public static class Loc
    {
        static readonly Dictionary<string, string> tr = new Dictionary<string, string>();

        public static bool IsTr
        {
            get
            {
                if (Settings.Language == "tr") return true;
                if (Settings.Language == "en") return false;
                if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr") return true;
                try { return CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "tr"; }
                catch (Exception) { return false; }
            }
        }

        public static string T(string key)
        {
            if (key == null) return "";
            // "Text|context" lets one English word have different Turkish labels (e.g. tab vs column)
            int bar = key.IndexOf('|');
            string shown = bar >= 0 ? key.Substring(0, bar) : key;
            if (!IsTr) return shown;
            string v;
            if (tr.TryGetValue(key, out v)) return v;
            return shown;
        }

        public static string Tr(string en, string trText)
        {
            return IsTr ? trText : en;
        }

        public static string F(string key, params object[] args)
        {
            return string.Format(CultureInfo.CurrentCulture, T(key), args);
        }

        static Loc()
        {
            Add("Add Torrent", "Torrent Ekle");
            Add("Add Magnet", "Magnet Ekle");
            Add("Resume", "Başlat");
            Add("Pause", "Duraklat");
            Add("Remove", "Kaldır");
            Add("Options", "Seçenekler");
            Add("Status", "Durum");
            Add("All", "Tümü");
            Add("Downloading", "İndiriliyor");
            Add("Seeding", "Tohumlanıyor");
            Add("Completed", "Tamamlandı");
            Add("Paused", "Duraklatıldı");
            Add("Active", "Etkin");
            Add("Errored", "Hatalı");
            Add("Name", "Ad");
            Add("Size", "Boyut");
            Add("Progress", "İlerleme");
            Add("Peers", "Kişi");
            Add("Peers|tab", "Kişiler");
            Add("Down Speed", "İndirme Hızı");
            Add("Up Speed", "Yükleme Hızı");
            Add("ETA", "TBS");
            Add("Ratio", "Oran");
            Add("Checking", "Denetleniyor");
            Add("Fetching metadata", "Üst veri alınıyor");
            Add("Stalled", "Beklemede");
            Add("Error", "Hata");
            Add("General", "Genel");
            Add("Files", "Dosyalar");
            Add("Trackers", "İzleyiciler");
            Add("Save Path", "Kayıt Yolu");
            Add("Total Size", "Toplam Boyut");
            Add("Downloaded", "İndirilen");
            Add("Uploaded", "Yüklenen");
            Add("Share Ratio", "Paylaşım Oranı");
            Add("Pieces", "Parçalar");
            Add("Info Hash", "Bilgi Karması");
            Add("Added On", "Eklenme Tarihi");
            Add("Completed On", "Tamamlanma Tarihi");
            Add("Connections", "Bağlantılar");
            Add("Seeds", "Gönderim");
            Add("Wasted", "Boşa Giden");
            Add("Address", "Adres");
            Add("Client", "İstemci");
            Add("Flags", "Bayraklar");
            Add("URL", "Adres");
            Add("Leechers", "Çekenler");
            Add("Last Announce", "Son Duyuru");
            Add("Not contacted", "Bağlanılmadı");
            Add("Working", "Çalışıyor");
            Add("Updating...", "Güncelleniyor...");
            Add("Open Folder", "Klasörü Aç");
            Add("Copy Magnet Link", "Magnet Bağlantısını Kopyala");
            Add("Force Recheck", "Yeniden Denetle");
            Add("Remove and Delete Files", "Kaldır ve Dosyaları Sil");
            Add("Select All", "Tümünü Seç");
            Add("Add Magnet Link", "Magnet Bağlantısı Ekle");
            Add("Paste one or more magnet links (one per line):", "Bir veya daha fazla magnet bağlantısı yapıştırın (her satıra bir tane):");
            Add("OK", "Tamam");
            Add("Cancel", "İptal");
            Add("Save to:", "Kaydedilecek yer:");
            Add("Browse...", "Gözat...");
            Add("Start torrent", "Torrent'i başlat");
            Add("Add", "Ekle");
            Add("Metadata will be downloaded from peers", "Üst veri eşlerden indirilecek");
            Add("File(s)", "dosya");
            Add("Downloads", "İndirmeler");
            Add("Default save folder:", "Varsayılan kayıt klasörü:");
            Add("Connection", "Bağlantı");
            Add("Listening port:", "Dinleme portu:");
            Add("Max connections per torrent:", "Torrent başına en çok bağlantı:");
            Add("Max global connections:", "Toplam en çok bağlantı:");
            Add("Speed limits in KiB/s (0 = unlimited)", "Hız sınırları, KB/sn (0 = sınırsız)");
            Add("Download limit:", "İndirme sınırı:");
            Add("Upload limit:", "Yükleme sınırı:");
            Add("Appearance", "Görünüm");
            Add("Style:", "Stil:");
            Add("Mode:", "Mod:");
            Add("Language:", "Dil:");
            Add("Automatic", "Otomatik");
            Add("Windows 10", "Windows 10");
            Add("Windows 11", "Windows 11");
            Add("Light", "Açık");
            Add("Dark", "Koyu");
            Add("English", "English");
            Add("Türkçe", "Türkçe");
            Add("The listening port changes after restart.", "Dinleme portu yeniden başlatınca değişir.");
            Add("Port, DHT and IPv6 changes apply after restart.", "Port, DHT ve IPv6 değişiklikleri yeniden başlatınca uygulanır.");
            Add("This torrent is already in the list.", "Bu torrent zaten listede.");
            Add("Invalid torrent file.", "Geçersiz torrent dosyası.");
            Add("Invalid magnet link.", "Geçersiz magnet bağlantısı.");
            Add("Remove torrent?", "Torrent kaldırılsın mı?");
            Add("Remove the selected torrent(s) from the list?", "Seçili torrent(ler) listeden kaldırılsın mı?");
            Add("Also delete downloaded files", "İndirilen dosyaları da sil");
            Add("Torrent files", "Torrent dosyaları");
            Add("All files", "Tüm dosyalar");
            Add("Select a folder", "Bir klasör seçin");
            Add("Port", "Port");
            Add("Free space", "Boş alan");
            Add("TorrentLite is already running.", "TorrentLite zaten çalışıyor.");
            Add("Error", "Hata");
            Add("Torrent", "Torrent");
            Add("Close", "Kapat");
            Add("Nothing selected", "Hiçbir şey seçilmedi");
            Add("Download", "İndirme");
            Add("Upload", "Yükleme");
            Add("Torrents", "Torrent");
            Add("Disk error", "Disk hatası");
            Add("Shutdown when done", "Bitince bilgisayarı kapat");
            Add("Show country flags next to peers", "Eşlerin yanında ülke bayraklarını göster");
            Add("Open", "Aç");
            Add("Stop", "Durdur");
            Add("Stopped", "Durduruldu");
            Add("Priority", "Öncelik");
            Add("Torrent priority", "Torrent önceliği");
            Add("File priority", "Dosya önceliği");
            Add("High", "Yüksek");
            Add("Normal", "Normal");
            Add("Low", "Düşük");
            Add("Do not download", "İndirme");
            Add("Select all files", "Tüm dosyaları seç");
            Add("Deselect all files", "Tüm seçimleri kaldır");
            Add("TorrentLite Setup", "TorrentLite Kurulumu");
            Add("A lightweight BitTorrent client", "Hafif bir BitTorrent istemcisi");
            Add("Install location:", "Kurulum konumu:");
            Add("Create a desktop shortcut", "Masaüstü kısayolu oluştur");
            Add("Open .torrent files with TorrentLite", ".torrent dosyalarını TorrentLite ile aç");
            Add("Open magnet links with TorrentLite", "Magnet bağlantılarını TorrentLite ile aç");
            Add("Launch TorrentLite when finished", "Bitince TorrentLite'ı başlat");
            Add("Install", "Kur");
            Add("Finish", "Bitir");
            Add("Installing...", "Kuruluyor...");
            Add("Installation complete.", "Kurulum tamamlandı.");
            Add("Setup package is damaged.", "Kurulum paketi bozuk.");
            Add("Uninstall TorrentLite", "TorrentLite'ı Kaldır");
            Add("Remove TorrentLite from this computer?", "TorrentLite bu bilgisayardan kaldırılsın mı?");
            Add("Also delete settings and torrent list", "Ayarları ve torrent listesini de sil");
            Add("Uninstall", "Kaldır");
            Add("TorrentLite was removed.", "TorrentLite kaldırıldı.");
            Add("Enable DHT (restart required)", "DHT'yi etkinleştir (yeniden başlatma gerekir)");
            Add("DHT", "DHT");
            Add("Exit", "Çıkış");
            Add("TorrentLite keeps running in the system tray.", "TorrentLite sistem tepsisinde çalışmaya devam ediyor.");
            Add("Ask where to save when adding a torrent", "Torrent eklerken kayıt yerini sor");
            Add("Shutting down", "Bilgisayar kapatılıyor");
            Add("All downloads are finished.", "Tüm indirmeler tamamlandı.");
            Add("The computer will shut down in {0} seconds.", "Bilgisayar {0} saniye içinde kapatılacak.");
            Add("Shut down now", "Şimdi kapat");
            Add("Connecting...", "Bağlanıyor...");
            Add("Force Reannounce", "Yeniden Duyur");
            Add("Open File Location", "Dosya Konumunu Aç");
            Add("The file does not exist yet.", "Dosya henüz yok.");
            Add("Enable DHT (decentralized network) to find more peers", "Daha çok kişi bulmak için DHT'yi (merkezsiz ağ) etkinleştir");
            Add("Enable Peer Exchange (PeX) to find more peers", "Daha çok kişi bulmak için Kişi Takası'nı (PeX) etkinleştir");
            Add("Enable Local Peer Discovery to find more peers", "Daha çok kişi bulmak için Yerel Kişi Keşfi'ni etkinleştir");
            Add("Enable IPv6 support", "IPv6 desteğini etkinleştir");
            Add("Show country flags next to peer addresses", "Kişi adreslerinin yanında ülke bayraklarını göster");
            Add("Encryption:", "Şifreleme:");
            Add("Constant seeding (keep seed connections alive)", "Sürekli seed (seed bağlantılarını canlı tut)");
            Add("Off", "Kapalı");
            Add("Preferred", "Tercih edilen");
            Add("Required", "Zorunlu");
            Add("Add a Windows Firewall rule (recommended)", "Windows Güvenlik Duvarı'na kural ekle (önerilir)");
            Add("Enable long path support (over 260 characters)", "Uzun yol desteğini etkinleştir (260 karakterden uzun yollar)");
            Add("Administrator permission will be requested once for these two options.", "Bu iki seçenek için yönetici izni bir kez istenecek.");
            Add("Installed. Firewall / long path steps were skipped (no administrator permission).", "Kuruldu. Güvenlik duvarı / uzun yol adımları atlandı (yönetici izni verilmedi).");
            Add("Installation complete. Firewall rule and long path support are active.", "Kurulum tamamlandı. Güvenlik duvarı kuralı ve uzun yol desteği etkin.");
        }

        static void Add(string en, string t)
        {
            tr[en] = t;
        }
    }
}

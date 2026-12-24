<div align="center">
  <a href="https://myusufgultekin.web.app/"><img src="./assets/myg-project-banner.svg" alt="MYG COM MANAGER — MYG Tech" width="100%"></a>
  <p><a href="https://github.com/nicewo/MyG.ComManager/releases/latest"><img src="https://img.shields.io/github/v/release/nicewo/MyG.ComManager?style=for-the-badge&label=LATEST%20RELEASE" alt="Latest release"></a> <a href="https://github.com/nicewo/MyG.ComManager/actions/workflows/build.yml"><img src="https://img.shields.io/github/actions/workflow/status/nicewo/MyG.ComManager/build.yml?style=for-the-badge&label=BUILD" alt="Build"></a> <img src="https://img.shields.io/badge/WINDOWS-10%2F11-2563EB?style=for-the-badge&logo=windows&logoColor=white" alt="Windows"></p>
  <p><a href="https://myusufgultekin.web.app/">MYG TECH</a> · <a href="https://github.com/nicewo">GitHub Profile</a></p>
</div>

---

<p align="center">
  <img src="assets/app-256.png" width="128" alt="MyG Com Manager">
</p>

<h1 align="center">MyG Com Manager</h1>

<p align="center">
  <b>Gömülü kart, PLC ve saha cihazları için Windows seri port, Modbus RTU ve USB HID aracı</b><br>
  MYG Tech tarafından geliştirilmektedir.
</p>

<p align="center">
  <a href="https://github.com/nicewo/MyG.ComManager/releases/latest"><b>⬇ İndir (Setup.exe)</b></a>
</p>

---

## Kurulum

[Releases](https://github.com/nicewo/MyG.ComManager/releases/latest) sayfasından **`MyG.ComManager-win-Setup.exe`** indirip çalıştır. Kurulum yönetici izni istemez (kullanıcı klasörüne kurulur), .NET gömülüdür.

> Eski adıyla **UART Com Manager 2.0.x** kuruluysa kendini bu sürüme güncelleyemez (paket kimliği değişti): yenisini kur, eskisini *Ayarlar → Uygulamalar*'dan kaldır. Ayarlar, hızlı komutlar ve geçmiş ilk açılışta otomatik taşınır.

Açılışta internet varsa GitHub'daki son sürüm denetlenir ve arka planda indirilir. Üstte turuncu bant çıkınca **Şimdi yeniden başlat ve kur** → güncellenir. Basmazsan program kapanınca sessizce kurulur.

## Ne yapar

| Bölüm | İş |
|---|---|
| **Seri port** | COM portlar Windows'taki cihaz adıyla listelenir (`COM5 · USB-SERIAL CH340`, üretici, VID/PID). Cihaz takılıp çıkarılınca liste kendiliğinden yenilenir. Baud listeden seçilir ya da elle yazılır (50 – 20 000 000). Veri biti 5–8, parite N/E/O/M/S, stop biti 1/1.5/2, akış kontrolü yok / RTS-CTS / XON-XOFF. |
| **Kopunca yeniden bağlan** | USB-seri dönüştürücü çekilince bağlantı koptu diye işaretlenir; aynı port geri takılınca aynı ayarlarla kendiliğinden bağlanır. |
| **Kontrol hatları** | DTR ve RTS bağlıyken canlı açılıp kapatılabilir (Arduino DTR ile reset atar). CTS / DSR / DCD girişleri 250 ms'de bir okunup yanar. |
| **USB HID** | HID cihazları VID:PID, ürün adı, üretici, seri no ve rapor boyutlarıyla listelenir. Bağlanınca her giriş raporu ayrı satırda HEX görünür. Çıkış raporu gönderilir: rapor kimliği + veri, cihazın rapor boyutuna sıfırla tamamlanır. Klavye/fare gibi Windows'un tuttuğu cihazlar açılamaz. |
| **Terminal** | RX yeşil, TX turuncu etiketle; program mesajları gri/sarı/kırmızı. Zaman damgası (ms), HEX görünüm, kontrol karakterlerini `⟨0D⟩` biçiminde gösterme, TX'i gizle/göster, otomatik kaydırma. Parça parça gelen veri satırda birleştirilir: LF'de yeni satır ve/veya **paket boşluğu** (varsayılan 100 ms veri gelmezse yeni satır). Son 5000 satır tutulur, liste sanal (yüksek baud'da donmaz). RX/TX bayt sayacı. |
| **Gönderme** | Metin ya da HEX (`01 03 00 0A`, `0x01,0x03`, `0103000A`). Metinde kaçış dizileri: `\r \n \t \0 \\ \xHH`. Satır sonu: yok / CR / LF / CR+LF. Sağlama ekleme: **CRC16 Modbus**, XOR, toplam. Periyodik gönderim (ms). ↑ ↓ ile son 50 komut. |
| **Hızlı komutlar** | Gönderme kutusundaki komut **Kutudakini ekle** ile kaydedilir; tıkla = gönder, sağ tık = kutuya al / sil. |
| **Metin kodlaması** | UTF-8, Windows-1254 (Türkçe), ASCII, ISO-8859-9, ISO-8859-1. Değiştirince ekrandaki satırlar yeniden çözülür. |
| **Modbus RTU master** | Sağ üstte **Modbus RTU** sekmesi, sol taraftaki seri port bağlantısını kullanır (USB-RS485 dönüştürücü). Okuma: 01 coil, 02 dijital giriş, 03 holding, 04 input register; sorgu tek sefer (F5) ya da **Sürekli oku** ile periyodik. Yazma: 05, 06, 15, 16 — tablodaki satıra çift tıkla = o adres yazma alanına gelir. Değer formatı UInt16 / Int16 / HEX / Binary / UInt32 / Int32 / Float32, 32 bitte **word swap (CD AB)**. Değişen değerler turuncu yanar. Zaman aşımı, CRC hatası, istisna kodu (Türkçe açıklamalı) ve uyumsuz cevap ayrı sayılır; tüm çerçeveler HEX trafik listesinde. Çerçeveler arası 3.5 karakter sessizlik otomatik. Gönderdiğini geri okuyan dönüştürücüler için **Yankıyı atla**. |
| **Otomatik algıla** | Modbus sayfasında **Otomatik algıla** sekmesi. **Tara**: seçili portta 7 baud (9600…115200, 2400, 4800) × RTU 8E1/8N1/8O1/8N2, ASCII 7E1/7O1/8N1/8E1 ve MKS servo protokolü (FA/FB, 25000/256000 baud dahil) denenir. Her ayarda yalnız okuma sorgusu gider (03, adres 0, 1 register / MKS 3A) — **asla yazmaz**. Cihaz istisna cevabı dönse bile CRC/LRC tuttuğu için ayar doğru sayılır. Hızlı taramada Slave kutusundaki adres + 1, 2, 3 denenir (yaklaşık 20 sn); **Tüm hat** açıksa bulunan ayarda 1–247 taranır. **Sadece dinle**: hiçbir şey göndermeden, hatta konuşan bir master varsa çerçevelerinden baud/format/slave'leri bulur. Yankı yapan dönüştürücüler kendiliğinden fark edilir; cevap çözülemeyen ama veri gelen ayarlar ipucu olarak listelenir. Sonuçtaki **Bağlan** soldaki ayarları ve Modbus sayfasını doldurup bağlanır (MKS'de Terminal'i HEX + toplamla hazırlar). |
| **Modbus ASCII** | Modbus sayfasında **ASCII kipi** (`:` + HEX + LRC + CR LF): okuma, yazma, toplu aktarım ASCII'de de çalışır; trafik metin olarak görünür. Delta DVP fabrika ayarı ASCII 9600 7E1. |
| **Modbus TCP** | Modbus sayfasında **Bağlantı: TCP** seçilir, IP + port (502) yazılıp **Bağlan**; birim no olarak Slave kutusu kullanılır (MBAP çerçeve, işlem no/uzunluk doğrulaması, kopunca sonraki istekte otomatik yeniden bağlanma). Okuma, yazma, sürekli okuma ve toplu aktarım TCP'de de çalışır; son adres hatırlanır. ASCII kipi, yankı atlama ve Otomatik algıla (MKS dahil) yalnız seri portta olduğundan TCP'de pasiftir. |
| **Modbus toplu aktarım** | Modbus sayfasında **Toplu aktarım** sekmesi: bir slave'den istenen kadar register/bit okunur (125 register / 2000 bit sınırını aşınca otomatik bloklara bölünür), tabloda değerler elle düzenlenebilir, **CSV dışa/içe aktar** (Excel'de açılır, `;` ayraçlı; elle yazılmış `D10,100` gibi dosyalar da okunur), sonra **başka bir slave'e toplu yazılır**. Örnek: slave 2'den D0'dan 120 register oku → slave 3'e yaz. Ardışık adresler tek istekte gider (16/15); çoklu yazmayı desteklemeyen cihazlar için **tek tek (06/05)**. Yazmadan önce onay sorulur; isteğe bağlı **geri okuyup doğrulama**, farklı çıkan adresler ✗ işaretlenir. Zaman aşımı / CRC hatasında her istek 2 kez daha denenir; **Durdur** ile kesilebilir. |
| **Cihaz şablonu** | Modbus sayfasında **Cihaz şablonu** sekmesi: ad, tür (coil/giriş/holding/input), adres (Delta yazımı da olur), biçim, çarpan ve birimden oluşan satırlar `%AppData%\MYG TECH\ComManager\sablonlar\*.json` olarak saklanır; **Oku** / **Sürekli oku** ile değer (çarpanlı), ham ve son okuma görünür. Bitişik adresler tek istekte okunur, okunamayan satır kırmızı olur. Satır ekle/düzenle/sil, şablon kopyala, JSON dışa/içe aktar. Hazır şablon gelmez; boş başlanır. |
| **Canlı trend** | Şablon satırındaki **Grafik** kutusuyla (en çok 6 seri) değerler paketsiz çizilen grafikte izlenir: 1 dk / 5 dk / 30 dk / 2 saat penceresi, otomatik dikey ölçek, imleçte değer, seri rengi ve son değer, **Duraklat**. Seri başına en çok 20.000 örnek tutulur; okuma hatasında çizgide boşluk kalır. **CSV'ye kaydet** zaman damgası + seçili serileri `;` ayırıcılı, UTF-8 BOM'lu yazar. |
| **Delta DVP adresleri** | Adres alanına doğrudan `D100`, `M10`, `X7`, `Y17` (X/Y sekizlik), `T5`, `C3`, `S0` yazılabilir; Modbus adresine çevrilir (D0 = 0x1000, M0 = 0x0800, X0 = 0x0400, Y0 = 0x0500, D4096+ = 0x9000, M1536+ = 0xB000). **Delta adları** açıkken tabloda karşılıkları görünür. `0x1064`, `1064h` ve düz ondalık da olur. |
| **Kaydet / kopyala** | Terminal zaman damgalı `.txt` olarak kaydedilir. Seçili satırlar (Ctrl+C) ya da tümü panoya kopyalanır. Ctrl+L = temizle. |

Aynı anda birden fazla kopya açılabilir (iki ayrı portu yan yana izlemek için).

### Eski sürümden farkı
Önceki tek pencerelik sürüm (`UartComManager/`, .NET 8, code-behind) baştan yazıldı:
- Okuma `DataReceived` + `Dispatcher.Invoke` yerine ayrı bir okuma döngüsünde; ekran 40 ms'de bir toplu güncellenir. Veri akarken port kapatınca arayüz kilitlenmez.
- USB çekilince `IsOpen` true kalsa bile kopma algılanır (okuma hatası + Windows cihaz değişikliği bildirimi).
- HID sekmesi artık gerçekten bağlanıp okuyor/yazıyor (HidLibrary yerine HidSharp).
- Türkçe karakterler bozulmuyor (varsayılan UTF-8, Windows-1254 seçilebilir).
- Kurulum + GitHub Releases üzerinden otomatik güncelleme.

## Ayarlar ve günlük
`%AppData%\MYG TECH\ComManager\` (eski sürümde `...\UartComManager\`)
- `settings.json` — son port ve ayarlar, görünüm seçenekleri, komut geçmişi, hızlı komutlar (ad düzenlemek için buradaki `QuickCommands` → `Name`)
- `app.log` — bağlantı olayları ve hatalar

## Geliştirme
```
dotnet build MyG.ComManager.slnx
dotnet test --solution MyG.ComManager.slnx
```
.NET 10 SDK, WPF, CommunityToolkit.Mvvm, System.IO.Ports, System.Management, HidSharp, Velopack.

| Proje | İçerik |
|---|---|
| `src/MyG.ComManager.Core` | Arayüzden bağımsız mantık: HEX/kaçış ayrıştırma, CRC16 Modbus/XOR/toplam, satır birleştirme, metin kodlamaları, Modbus RTU/ASCII çerçeve/master, MKS protokolü, pasif dinleme çözücüsü, algılama planı, toplu blok planlama, CSV yedek biçimi, Delta DVP adres haritası, register formatları |
| `src/MyG.ComManager` | WPF uygulaması: `SerialSession`, `HidSession`, `PortCatalog` (WMI), ayarlar, güncelleme, MVVM |
| `tests/MyG.ComManager.Core.Tests` | xUnit v3 testleri (Linux'ta da koşar); Modbus master sahte slave ile uçtan uca (parçalı cevap, zaman aşımı, istisna, yankı, iptal) |

`main`'e her push'ta `src/` değiştiyse GitHub Actions `2.1.<çalıştırma no>` sürümünü derleyip Release olarak yayınlar; kurulu programlar bunu otomatik alır. Elle yayın: *Actions → build → Run workflow*. Geliştirme derlemesi (kurulum dışı) güncelleme denetlemez.

## Lisans

© 2026 Muhammed Yusuf Gültekin (MYG TECH)

Bu program **GPL-3.0-or-later** lisansıyla dağıtılır; tam metin için [LICENSE](LICENSE). Üçüncü taraf bileşenler ve lisansları: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

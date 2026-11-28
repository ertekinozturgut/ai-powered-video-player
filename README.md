# VideoAtlas

.NET 10 ile video kütüphanesi, zaman kodlu transkripsiyon, SRT dışa aktarma, konu gruplama, kaynaklı video sohbeti ve iptal edilebilir iframe paylaşımı.

Geliştirme altyapısı: [ertekinozturgut/agent-squad](https://github.com/ertekinozturgut/agent-squad), MIT; kaynak sürümü ve uyarlamalar [plan belgesinde](docs/PLAN.md). Agent Squad bir AI runtime olarak sunulmaz; mimari ve kalite yaklaşımı kullanılır. Üçüncü taraf entegrasyonları için kullanıcıya bağlı anahtar, kapsam, analiz, sonuç ve denetim kayıtlarını içeren [Analysis API v1](docs/API.md) bulunur.

## Hızlı başlangıç

Gerekenler: `global.json` ile sabitlenen .NET 10 SDK, Node.js 22+, FFmpeg/FFprobe (libx264 ve AAC), Linux/macOS veya WSL.

```bash
bash scripts/setup.sh
bash scripts/dev.sh
```

Geliştirme sunucusu 5080 portunu kullanır. Development ortamında kayıt açık; Production ortamında kapalıdır. Hazır veya sabit parolalı hesap yoktur. Formdan kendi geliştirme hesabınızı oluşturun. Bulut onboarding arayüzü localhost önizlemesi sağlamaz.

### Docker ile çalıştırma

Varsayılan Docker imajı FFmpeg, Local Whisper ve konuşmacı ayrımı bağımlılıklarını içerir:

```bash
cp .env.example .env
docker compose -f compose.local.yaml up -d --build
curl http://127.0.0.1:5080/health/ready
```

Windows PowerShell'de ilk komut `Copy-Item .env.example .env` şeklindedir. Yerel/üretim, Windows/Linux, yönetici hesabı, AI seçimi, HTTPS, güncelleme ve sorun giderme adımları için [Docker kurulum kılavuzuna](docs/DOCKER.md) bakın.

## Credential ve API anahtarları nerede tanımlanır?

VideoAtlas'ta iki farklı credential türü vardır:

1. **AI sağlayıcı credential'ları:** ElevenLabs, OpenRouter, OpenAI, Azure veya n8n çağrıları için uygulamanın kullandığı gizli değerlerdir. Önerilen yöntem, yönetici olarak `/admin/providers` sayfasından ilgili profili açıp anahtarı kaydetmektir. Değer ASP.NET Data Protection ile şifrelenerek SQLite'ta tutulur ve tekrar gösterilmez.
2. **VideoAtlas Analysis API credential'ları:** Harici uygulamaların VideoAtlas'a analiz göndermesi için üretilen `vat_...` anahtarlardır. Kullanıcılar `/account/profile`, yöneticiler `/admin/api` sayfasından oluşturabilir. Gizli değer yalnızca oluşturulduğu anda gösterilir; sunucuda sadece SHA-256 özeti saklanır.

Docker'da OpenRouter ve ElevenLabs için alternatif olarak `.env` kullanılabilir:

```dotenv
OPENROUTER_API_KEY=
ELEVENLABS_API_KEY=
# Yalnızca eski OpenAI uyumlu profil için:
AI_API_KEY=
AI_CHAT_MODEL=gpt-4o-mini
```

`.env` dosyası Git tarafından dışlanır; gerçek anahtarları `.env.example`, `appsettings.json`, Dockerfile, kaynak kod, issue veya dokümana yazmayın. Azure, n8n ve profil bazlı OpenAI anahtarları `/admin/providers` üzerinden tanımlanır. Ortam değişkenleriyle verilen OpenRouter/ElevenLabs anahtarları veritabanına kopyalanmaz; panelden kaydedilen profil anahtarı varsa o değer önceliklidir. SQLite dosyası ile `/data/keys` Data Protection dizinini birlikte yedekleyin. Ayrıntılar: [sağlayıcı ve credential kılavuzu](docs/PROVIDERS.md), [Analysis API kılavuzu](docs/API.md).

API anahtarı yokken uygulama yine açılır: SRT içe aktarma, anahtar kelime konuları ve açıkça etiketlenmiş alıntı araması çalışır. STT, LLM ve embedding sağlayıcıları **ayrı ayrı**, yalnızca yöneticilerin erişebildiği `/admin/providers` panelinden seçilir. Önerilen yapı: ElevenLabs `scribe_v1`, OpenRouter `openai/gpt-4.1-mini` ve `openai/text-embedding-3-small` (512 boyut). OpenAI, Azure Speech, Azure AI Foundry OpenAI v1 ve n8n adaptörleri de vardır. Yönetici rolü ve kurulum: [sağlayıcı kılavuzu](docs/PROVIDERS.md). Sohbette paylaşılmış gerçek anahtarları yenileyin. Bu ortamda canlı OpenRouter/ElevenLabs çağrıları ağ politikası nedeniyle henüz doğrulanmadı.

## Sayfalar

| Sayfa | Adres | Kullanım |
|---|---|---|
| Giriş / kayıt | `/account/login`, `/account/register` | Oturum açma; kayıt yalnızca izin verilen geliştirme kurulumlarında açıktır. |
| Video ve ses kütüphanesi | `/` | Medya yükleme, analiz seçenekleri, arama ve mevcut kayıtları açma. |
| Medya çalışma alanı | `/videos/{id}` | Oynatma, zaman kodlu transkript, konu başlıkları, sohbet, kalite kontrolü, konuşmacılar, SRT ve paylaşım. |
| Hesabım | `/account/profile` | Ad, e-posta, dil, parola ve kullanıcıya bağlı Analysis API credential'ları. |
| Paylaşılan oynatıcı | `/embed/{token}` | İptal edilebilir bağlantı/iframe; paylaşım ayarına göre anonim veya giriş zorunlu. |
| Gizlilik | `/privacy` | İşleme, kullanım ve saklama açıklamaları. |
| Sistem yönetimi | `/admin/system` | Kullanıcılar, hesap durumları, medya kayıtları, transkript ayrıntıları ve hatalar. |
| İşlemler ve kullanım | `/admin/operations` | Kuyruk, çalışan/tamamlanan işler, AI çağrıları, maliyet ve limit görünümü. |
| API yönetimi | `/admin/api` | Kullanıcıya credential bağlama, kapsam/süre seçme, iptal ve API istek logları. |
| AI sağlayıcıları | `/admin/providers` | STT, ikinci STT, LLM ve embedding profillerini ayrı yapılandırma ve seçme. |
| Dil yönetimi | `/admin/localization` | Dil ekleme, JSON içe/dışa aktarma, statik metinleri düzenleme ve AI ile eksikleri doldurma. |

Ekranların adım adım kullanımı, kullanıcı/yönetici akışları ve hata durumları için [uygulama kullanım kılavuzuna](docs/USER-GUIDE.md) bakın.

## Kullanım

Yeni: [işleme/kalite/paylaşım/kullanım geliştirmeleri](docs/IMPROVEMENTS.md) ve [gerçek video kabul ölçümleri](docs/ACCEPTANCE.md). İşlem ekranında iptal/devam, yönetimde kullanım/hata takibi; paylaşımda görünüm ve izinli hesap seçenekleri bulunur.

1. Video yükleyin; işleme ve gerekiyorsa dış AI aktarımını onaylayın. MP4/MOV/WebM; en fazla 512 MiB ve 2 saat. Destekleyen STT sağlayıcısında konuşmacı ayrımını açabilirsiniz. Sayıyı boş bırakırsanız otomatik tahmin edilir; isterseniz 2–32 arasında sabitleyebilirsiniz.
2. İş durumu otomatik yenilenir. AI yoksa zaman kodlu SRT içe aktarın. SRT içe aktarımı mevcut metni değiştirir. Yeniden analiz, varsa metni yeniden kullanır ve AI konu başlıklarını üretir.
3. Metin satırına veya konu başlığına tıklayın; video o ana atlar. Metinde arama ve kategori filtresi vardır.
4. Sorunuzu yazın; cevaptaki kaynak düğmeleri ilgili zamana götürür. AI yanıtlarını kaynaklarla doğrulayın. Uzun videolarda bağlam seçimi sınırlıdır; tüm video hakkında eksiksiz çıkarım garantisi yoktur.
5. SRT indirin. “Paylaş ve göm” ile 1–90 günlük bağlantı ve iframe HTML alın. Site allowlist'i yalnızca gömmeyi sınırlar; linki bilen kişiler doğrudan açabilir.
6. Paylaşımı kapatmak tüm paylaşım uçlarını geçersiz kılar. Video silme medya, döküm ve paylaşım kaydını kaldırır.
7. Yüklerken veya video ekranındaki **Terimler ve yönergeler** bölümünden videoya özel sözlük/açıklama ve analiz tercihleri girin.
8. **Transkript kalite kontrolü** ile şüpheli bölümleri filtreleyin; sesi dinleyin, AI önerisi veya hedefli STT isteyin. Her konuşma satırındaki **AI ile düzelt** eylemi tüm konuşmanın dilini, konusunu, tekrar eden özel ad/marka/lokasyon yazımlarını bağlam olarak kullanır. Metin ve zaman düzeltmeleri açık onayla uygulanır; ham metin korunur, konular ve indeks yeniden hazırlanır. [Kalite kontrol kılavuzu ve sınırları](docs/TRANSCRIPT-QUALITY.md).
9. Konuşmacı ayrımlı analizden sonra oluşan konuşmacı etiketlerine ad/rol verin. Bitmiş bir analizi sonradan konuşmacı ayrımlı hale getirmek, sesin STT sağlayıcısına yeniden gönderilmesini ve tüm türetilmiş analizin yeniden kurulmasını gerektirir.

## Test ve dağıtım

```bash
dotnet test VideoAtlas.sln
npx playwright install chromium
npm run test:e2e
# Sistemde kurulu Chromium varsa:
CHROMIUM_PATH=/usr/bin/chromium npm run test:e2e
docker compose up -d --build
```

Docker Compose için önce `.env.example` içeriğini `.env` dosyasına alın; domain, ACME e-postası ve AI anahtarını güvenli şekilde girin. [Docker kurulum kılavuzu](docs/DOCKER.md), [üretim işletim kılavuzu](docs/OPERATIONS.md), [test kanıtları](docs/VALIDATION.md), [mimari plan](docs/PLAN.md), [Orbital arayüz tasarımı](docs/DESIGN.md).

## Yapı

Gerçek arayüzden kullanım demosunu yeniden üretmek için [demo kayıt kılavuzu](docs/DEMO.md). Teslim paketi masaüstü/mobil MP4, açıklama altyazıları, örnek video/SRT ve çevrimdışı bölüm seçmeli izleyici içerir.

- `src/VideoAtlas.Domain`: video durumları, segment/konu modelleri.
- `src/VideoAtlas.Application`: erişim, kütüphane, SRT, arama ve kaynak doğrulamalı sohbet.
- `src/VideoAtlas.Infrastructure`: SQLite/Identity, FFmpeg, bağımsız AI adaptörleri/factory, şifreli sağlayıcı ayarları ve kalıcı işçi.
- `src/VideoAtlas.Web`: Razor, JSON API, oturum/CSRF, responsive JavaScript arayüzü.
- `src/VideoAtlas.Mcp`: Windows/Linux üzerinde stdio ile çalışan yerel ses analiz MCP sunucusu; Whisper transkripsiyonu, otomatik veya sabit sayılı konuşmacı ayrımı, yerel konu bölümlendirme ve SRT üretimi. Kurulum ve istemci örnekleri: [MCP kılavuzu](docs/MCP.md).
- `tests`: xUnit, gerçek assembly mimari kontrolleri, API/FFmpeg ve Playwright testleri. Varsayılan tarayıcı testleri 5090/5091 portlarında ayrı geçici verilerle, canlı anahtarlardan yalıtılmış çalışır.
- `vendor/agent-squad`: kullanılan kaynak sürümü ve lisansı.

İlk dağıtım tek uygulama örneği ve kalıcı yerel disk içindir; çoklu replica desteklenmez. Harici AI ücretleri size aittir. Kayıtlı kullanıcı izolasyonu vardır; kurumsal SSO, ekip rolleri, ödeme ve canlı yayın kapsam dışındadır. Konuşmacı ayrımı ElevenLabs, local Whisper ve uyumlu n8n STT akışlarında desteklenir; OpenAI/Azure adaptörleri bu özelliği desteklemez. Local Whisper konuşmacı ayrımı sesi makineden çıkarmadan Resemblyzer ses gömmeleri, akustik/frekans özellikleri, varsa stereo kanal ipuçları ve kümeleme ile çalışır; `python -m pip install -r requirements-local-whisper.txt` bağımlılıkları kurulmalıdır. Otomatik kişi sayısı bir tahmindir; örtüşen veya birbirine çok benzeyen seslerde kullanıcı sabit sayı vermelidir.

Video sahne analizi PySceneDetect ile görüntü geçişlerini zaman aralıklarına böler; FFmpeg her aralıktan temsilî kare çıkarır. Yerel Ollama Qwen3-VL kareyi aynı aralıktaki transkriptle birlikte inceler. Görsel açıklamalar ve metin parçaları `VideoScenes` / `MultimodalEvidence` tablolarında ortak RAG indeksine alınır. Yönetim → AI sağlayıcıları altından VLM ve embedding profillerini seçin; `--configure-visual-analysis` bu iki yerel rotayı seçerken mevcut STT/sohbet sağlayıcılarını korur. `--configure-ollama` komutu chat'i de yerel Ollama'ya alır. Kareler yalnızca loopback Ollama'ya gider.

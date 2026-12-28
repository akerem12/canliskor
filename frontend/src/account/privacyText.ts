// The privacy notice. What it says has to be what the site does: whoever changes how data is kept or who gets it
// changes this too (and the tables in the README).

import type { Language } from '../i18n/language'

export interface PrivacySection {
  title: string
  /** A string is a paragraph, a list its points. */
  body: (string | string[])[]
}

export interface PrivacyText {
  title: string
  updated: string
  intro: string
  contact: (email: string) => string
  noContact: string
  sections: PrivacySection[]
}

export const privacyText: Record<Language, PrivacyText> = {
  tr: {
    title: 'Aydınlatma metni',
    updated: 'Son güncelleme: 28 Aralık 2026',
    intro: 'CanlıSkor, kişisel bir hobi projesidir. Bu metin, 6698 sayılı Kişisel Verilerin Korunması Kanunu (KVKK) kapsamında hangi verilerin neden işlendiğini anlatır. Sitede reklam, izleme veya istatistik aracı yoktur.',
    contact: email => `Veri sorumlusu bu siteyi işleten kişidir. Verilerinle ilgili her konuda şu adrese yazabilirsin: ${email}`,
    noContact: 'Veri sorumlusu bu siteyi işleten kişidir. İletişim adresi henüz eklenmedi.',
    sections: [
      {
        title: 'Hesap açmadan kullanırsan',
        body: [
          'Favorilerin, takip ettiğin oyuncular, dil, tema ve oran tercihlerin yalnızca kendi cihazında, tarayıcının deposunda durur. Bildirimleri açmadıkça veya bir hesaba aktarılmasını istemedikçe sunucuya gönderilmez.',
          'Sabitlediğin maçlar, skor gizleme, az veri ve sessiz saat ayarların ile son yedi günde gösterilen en çok 50 bildirimin listesi, hesabın olsa bile kendi cihazında durur. Bildirim listesi hesaptan çıktığında silinir; istediğin zaman kendin de silebilirsin.',
          'Sunucu, aşırı isteği ve kötüye kullanımı engellemek için IP adresini kısa bir süre bellekte tutar; veritabanına yazmaz.',
          'Takım armaları ve fotoğraflar doğrudan kaynak sitelerden (ESPN, Wikipedia, Formula1.com ve benzerleri) yüklenir. Bu siteler, her web sayfasında olduğu gibi IP adresini görür.',
        ],
      },
      {
        title: 'Bildirimleri açarsan',
        body: [
          'Bildirim gönderebilmek için şunlar sunucuda saklanır:',
          [
            'tarayıcının veya telefonun bildirim adresi,',
            'hangi takım, maç ve oyuncular için hangi bildirimleri istediğin,',
            'seçtiysen bu cihazın sessiz saatleri ve bildirimlerde skorların gizlenmesi,',
            'bildirimlerin dili ve cihaza verilen rastgele bir numara.',
          ],
          'Hesabın yoksa veya giriş yapmadıysan bunlar adınla veya e-posta adresinle ilişkilendirilmez. Giriş yaptığında bu cihazın bildirim kaydı hesabına bağlanır ve hangi maçların bildirileceğini hesabın belirler; çıkış yaptığında o kayıt silinir.',
          'Bildirimi kapattığında kayıt silinir; bir yıl boyunca kullanılmayan cihazların kaydı da kendiliğinden silinir. Çıkış yapmadan yalnızca süresi dolan bir oturum bildirimleri durdurmaz; hesap sayfasındaki cihaz listesinden durdurabilirsin.',
        ],
      },
      {
        title: 'Hesap açarsan',
        body: [
          'Hesap isteğe bağlıdır. Ad, telefon numarası veya doğum tarihi istenmez. Saklananlar:',
          [
            'e-posta adresin: giriş, adres doğrulama ve şifre yenileme için,',
            'şifrenin geri çevrilemeyen bir özeti; şifrenin kendisi saklanmaz,',
            'açık oturumların: "iPhone · Safari" gibi kaba bir cihaz adı, açılış ve son kullanım zamanı. IP adresi kaydedilmez,',
            'giriş yapmışken seçtiğin favori takım ve ligler, takip ettiğin oyuncular ve onlar için seçtiğin bildirimler, tek tek açtığın veya kapattığın maç bildirimleri, dil, tema ve oran tercihin,',
            'hangi cihazlarında hesabın için bildirim açık olduğu.',
          ],
          'Hesapsızken bu cihaza kaydettiklerin kendiliğinden hesaba geçmez. Giriş yaptığında sorulur; yalnızca onaylarsan aktarılır ve aktarımın zamanı ile sonucu hesabında tutulur. Cihazında ise hesabının dili ve teması ile bu soruya verdiğin yanıt durur.',
          'Hukuki sebep, istediğin hizmetin verilmesi (KVKK m. 5/2-c) ve hesabın güvenliğinin sağlanmasıdır (m. 5/2-f). Veriler, formları doldurman ve siteyi kullanmanla elektronik olarak toplanır.',
        ],
      },
      {
        title: 'Çerez',
        body: [
          'Yalnızca giriş yaptığında tek bir çerez kullanılır. İçinde seni tanıtan bir bilgi değil, rastgele bir değer vardır; oturumun açık kalması için zorunludur. Başka çerez yoktur.',
        ],
      },
      {
        title: 'Ne kadar saklanır',
        body: [
          [
            'Oturumlar: son kullanımdan 24 saat, en fazla 7 gün sonra kapanır; "açık kalsın" dersen 30 gün. Kapanan oturumların kaydı 7 gün içinde silinir.',
            'Doğrulanmayan hesaplar: 7 gün sonra silinir.',
            'Tek bir maç için yapılan bildirim ayarı: maçın başlamasından 24 saat sonra geçersiz olur ve silinir.',
            'Hesap: sen silene kadar. Sildiğinde hesapla ilgili her şey hemen silinir; veritabanı hizmetinin kısa süreli yedek geçmişinde bir süre daha kalabilir.',
          ],
        ],
      },
      {
        title: 'Kimlerle paylaşılır',
        body: [
          'Veriler satılmaz ve reklam için kullanılmaz. Sitenin çalışması için şu hizmetler kullanılır:',
          [
            'Render: siteyi barındırır; bağlantı bilgilerini (IP adresi gibi) kendi kayıtlarında tutabilir.',
            'Neon: veritabanını barındırır.',
            'Google Firebase, Apple, Mozilla veya Microsoft: bildirimleri cihazına ulaştırır.',
            'E-posta gönderim hizmeti: doğrulama ve şifre e-postalarını adresine iletir.',
          ],
          'Bu hizmetlerin sunucuları Türkiye dışında olabilir; hesap açtığında veya bildirimleri açtığında yukarıdaki veriler yurt dışında işlenir.',
        ],
      },
      {
        title: 'Hakların',
        body: [
          'KVKK\'nın 11. maddesine göre verilerinin işlenip işlenmediğini öğrenebilir, bilgi ve düzeltme isteyebilir, silinmesini isteyebilir, işlenmesine itiraz edebilir ve zarara uğrarsan giderilmesini talep edebilirsin.',
          'Verilerini hesap sayfasından indirebilir ve hesabını oradan hemen silebilirsin. Diğer istekler için yukarıdaki adrese yaz; en geç 30 gün içinde yanıtlanır. Yanıtı yeterli bulmazsan Kişisel Verileri Koruma Kurulu\'na şikâyette bulunabilirsin.',
        ],
      },
    ],
  },
  en: {
    title: 'Privacy notice',
    updated: 'Last updated: 28 December 2026',
    intro: 'CanlıSkor is a personal hobby project. This notice says which data is processed and why, as Turkey’s Personal Data Protection Law (no. 6698, KVKK) asks for. There are no advertisements, trackers or statistics tools on this site.',
    contact: email => `The person who runs this site is responsible for your data. Write to this address about anything that concerns it: ${email}`,
    noContact: 'The person who runs this site is responsible for your data. A contact address hasn’t been added yet.',
    sections: [
      {
        title: 'Without an account',
        body: [
          'Your favourites, the players you follow, language, theme and odds setting stay on your own device, in the browser’s storage. They aren’t sent to the server unless you switch notifications on or ask for them to be moved into an account.',
          'The matches you pin, your settings for hidden scores, little data and quiet hours, and a list of the notifications of the last seven days (50 at most) stay on your own device, even if you have an account. The list is deleted when you sign out, and by you at any time.',
          'To hold back floods of requests and abuse, the server keeps your IP address in memory for a short time; it doesn’t write it to the database.',
          'Crests and photos are loaded straight from their sources (ESPN, Wikipedia, Formula1.com and the like). As with any web page, those sites see your IP address.',
        ],
      },
      {
        title: 'If you switch notifications on',
        body: [
          'To be able to notify you, the server keeps:',
          [
            'the notification address of your browser or phone,',
            'the teams, matches and players you want to hear about, and what about each player,',
            'this device’s quiet hours and that scores are to be hidden in notifications, if you chose that,',
            'the language of the notifications and a random number for the device.',
          ],
          'Without an account, or while you aren’t signed in, none of it is linked to your name or e-mail address. When you sign in, this device’s notification record is linked to your account, which then decides which matches you hear about; when you sign out, that record is deleted.',
          'It is also deleted when you switch notifications off, and by itself once a device hasn’t been used for a year. A session that only runs out doesn’t stop the notifications; the list of devices on the account page does.',
        ],
      },
      {
        title: 'If you open an account',
        body: [
          'An account is optional. No name, phone number or date of birth is asked for. What is kept:',
          [
            'your e-mail address: for signing in, confirming the address and choosing a new password,',
            'a digest of your password that can’t be turned back; the password itself is not kept,',
            'your sessions: a rough device name such as “iPhone · Safari”, when each began and was last used. No IP address,',
            'the favourite teams and leagues you choose while signed in, the players you follow and what you want to hear about each, the matches you switched notifications on or off for, and your language, theme and odds setting,',
            'which of your devices get notifications for the account.',
          ],
          'What you saved on this device without an account doesn’t move into it by itself. You are asked after signing in; it is carried over only if you agree, and the account keeps when that was and how it went. Your device keeps the account’s language and theme and your answer to that question.',
          'The legal grounds are providing the service you asked for (KVKK art. 5/2-c) and keeping the account secure (art. 5/2-f). The data is collected electronically, from the forms you fill in and your use of the site.',
        ],
      },
      {
        title: 'Cookie',
        body: [
          'A single cookie is used, and only while you are signed in. It holds a random value and nothing about you, and is needed to keep you signed in. There are no others.',
        ],
      },
      {
        title: 'How long it is kept',
        body: [
          [
            'Sessions end 24 hours after they were last used and after 7 days at the latest; after 30 days if you chose to stay signed in. The record of an ended one is deleted within 7 days.',
            'Accounts whose address was never confirmed are deleted after 7 days.',
            'A notification setting for a single match lapses 24 hours after kick-off and is deleted.',
            'Your account stays until you delete it. Everything about it is then deleted at once; it may remain in the database service’s short backup history for a while.',
          ],
        ],
      },
      {
        title: 'Who else gets it',
        body: [
          'Your data is not sold or used for advertising. The site runs on these services:',
          [
            'Render hosts the site and may keep connection details (such as IP addresses) in records of its own.',
            'Neon hosts the database.',
            'Google Firebase, Apple, Mozilla or Microsoft bring notifications to your device.',
            'An e-mail service delivers the mails for confirming your address and choosing a new password.',
          ],
          'Their servers may be outside Turkey; if you open an account or switch notifications on, the data above is processed abroad.',
        ],
      },
      {
        title: 'Your rights',
        body: [
          'Under article 11 of the KVKK you can ask whether your data is processed, ask for information, correction or deletion, object to the processing, and claim compensation for damage.',
          'You can download your data and delete your account at once on the account page. For anything else write to the address above; you get an answer within 30 days. If it doesn’t satisfy you, you can complain to the Turkish Personal Data Protection Board.',
        ],
      },
    ],
  },
}

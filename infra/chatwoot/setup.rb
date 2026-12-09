# Chatwoot setup for the office (TASK 07b, DECISIONS T-24). Run by scripts/*/chatwoot-setup with
# `rails runner`; safe to run again (it finds what exists and only fixes tokens and settings).
#
#   - the office's account (Arabic);
#   - «حازم (النظام)», an administrator nobody signs in as: .NET writes the client's messages and
#     Hazem's replies with its token (CHATWOOT_BOT_TOKEN), and ignores what it wrote itself;
#   - a Platform App (CHATWOOT_PLATFORM_TOKEN): .NET creates, disables and re-roles staff accounts;
#   - the API inbox «واتساب (حازم)»: no WhatsApp, no Meta. Its webhook calls the api on chatwoot_net,
#     signed with CHATWOOT_WEBHOOK_TOKEN (X-Chatwoot-Signature). Auto-assignment off: the office assigns;
#   - Chatwoot's first-run page closed: otherwise anyone who opens Chatwoot could make a super admin;
#   - v1.119: the 24-hour labels, the attribute «الرد مفتوح لحد» and the macro «📩 ابعت رسالة متابعة»;
#   - v1.120: the Dashboard App «⏳ وقت الرد» (apps/window.html), the 24 hours counting down in each conversation.
# Prints one JSON line with the ids; never a token.
require 'json'
require 'securerandom'
require 'digest'

def need(name)
  value = ENV.fetch(name, '')
  abort("#{name} is empty") if value.empty?
  value
end

account_name = 'مكتب سعد فتحي سعد'
inbox_name = 'واتساب (حازم)'
hazem_email = 'hazem@office.invalid'
webhook = 'http://api:8080/chatwoot/webhook'
secret = need('CHATWOOT_WEBHOOK_TOKEN')

ActiveRecord::Base.transaction do
  account = Account.find_by(name: account_name) || Account.create!(name: account_name, locale: 'ar')
  account.update!(locale: 'ar') unless account.locale == 'ar'

  hazem = User.find_by(email: hazem_email)
  unless hazem
    hazem = User.new(name: 'حازم (النظام)', display_name: 'حازم', email: hazem_email,
                     password: "#{SecureRandom.base58(40)}aA1!")
    hazem.skip_confirmation!
    hazem.save!
  end
  AccountUser.find_or_create_by!(account: account, user: hazem) { |au| au.role = :administrator }
  hazem.access_token.update!(token: need('CHATWOOT_BOT_TOKEN'))

  app = PlatformApp.find_by(name: 'office-api') || PlatformApp.create!(name: 'office-api')
  app.access_token.update!(token: need('CHATWOOT_PLATFORM_TOKEN'))
  PlatformAppPermissible.find_or_create_by!(platform_app: app, permissible: account)
  PlatformAppPermissible.find_or_create_by!(platform_app: app, permissible: hazem)

  inbox = account.inboxes.find_by(name: inbox_name)
  if inbox
    inbox.channel.update!(webhook_url: webhook, secret: secret)
  else
    channel = Channel::Api.create!(account: account, webhook_url: webhook, secret: secret)
    inbox = Inbox.create!(account: account, name: inbox_name, channel: channel)
  end
  inbox.update!(enable_auto_assignment: false) if inbox.enable_auto_assignment

  # v1.119 (TASK 22): WhatsApp's 24 hours, shown to the staff. The three labels the api keeps on each conversation (Chatwoot
  # takes letters, digits and «-» only), the attribute «الرد مفتوح لحد», and the macro «📩 ابعت رسالة متابعة»: it writes that
  # private note, and the api sends the follow-up template (Office.Application.Chatwoot.FollowUps).
  { 'الرد-مفتوح' => '#2E9E5B', 'باقي-أقل-من-ساعتين' => '#E3A008', 'محتاج-رسالة-متابعة' => '#D0342C' }.each do |title, color|
    label = account.labels.find_by(title: title) || account.labels.new(title: title)
    label.update!(color: color, show_on_sidebar: true, description: 'نافذة واتساب (24 ساعة)')
  end
  CustomAttributeDefinition.find_or_create_by!(account: account, attribute_key: 'window_until',
                                               attribute_model: 'conversation_attribute') do |d|
    d.attribute_display_name = 'الرد مفتوح لحد'
    d.attribute_display_type = 'text'
  end
  follow_up = Macro.find_by(account: account, name: '📩 ابعت رسالة متابعة') ||
              Macro.new(account: account, name: '📩 ابعت رسالة متابعة', created_by: hazem)
  follow_up.update!(visibility: :global, updated_by: hazem,
                    actions: [{ 'action_name' => 'add_private_note', 'action_params' => ['📩 ابعت رسالة متابعة'] }])

  # v1.120: «⏳ وقت الرد», a tab beside the messages of every conversation: WhatsApp's 24 hours counting down (apps/window.html,
  # served by Chatwoot from /app/public/hazem). Chatwoot tells browsers to keep its static files a year, so the address carries
  # the page's own hash: a changed page is a new address.
  page = File.read(File.join(__dir__, 'apps', 'window.html'))
  version = Digest::SHA256.hexdigest(page)[0, 10]
  url = "#{ENV.fetch('FRONTEND_URL').chomp('/')}/hazem/window.html?v=#{version}"
  window_app = DashboardApp.find_by(account: account, title: '⏳ وقت الرد') ||
               DashboardApp.new(account: account, title: '⏳ وقت الرد', user: hazem)
  window_app.update!(content: [{ 'type' => 'frame', 'url' => url }])

  ::Redis::Alfred.delete(::Redis::Alfred::CHATWOOT_INSTALLATION_ONBOARDING)

  puts({ account_id: account.id, inbox_id: inbox.id, inbox_identifier: inbox.channel.identifier,
         hazem_user_id: hazem.id, platform_app_id: app.id }.to_json)
end

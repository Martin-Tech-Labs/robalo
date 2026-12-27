import { randomUUID } from 'node:crypto';
import { expect } from 'chai';
import { afterEach, describe, it } from 'mocha';
import { chromium, type Browser, type Page } from 'playwright';

import ControllerApi from '../Api/controllerApi.ts';
import type { Link } from '../Api/Types/link.d.ts';
import type { ServiceDiscovery } from '../Api/Types/service-discovery.d.ts';
import type { Thread } from '../Api/Types/thread.d.ts';

describe('7 - Web App @webapp', () => {
    let browser: Browser | undefined;
    let page: Page;
    const createdChats: Link[] = [];

    afterEach(async function () {
        this.timeout(30_000);
        try {
            if (this.currentTest?.isFailed() && page && !page.isClosed()) {
                await page.screenshot({ path: 'TestResults/webapp-failure.png', timeout: 5000 });
            }
        } finally {
            await Promise.all([
                browser?.close(),
                ...createdChats.splice(0).map(link => ControllerApi.delete(link).expect(204))
            ]);
        }
    });

    it('opens the discovered app, exchanges messages and switches between two chats', async function () {
        this.timeout(30_000);
        const discovery = (await ControllerApi.serviceDiscovery().expect(200)).body as ServiceDiscovery;
        browser = await chromium.connect('ws://127.0.0.1:3000/', {
            exposeNetwork: '<loopback>',
            timeout: 15_000
        });
        page = await browser.newPage();
        page.setDefaultTimeout(15_000);
        await page.goto(discovery._links.app.href);

        const messages = page.getByRole('region', { name: 'messages', exact: true });
        const chat = (title: string) => page.getByRole('button', { name: title, exact: true });
        const message = (text: string) => messages.locator('.chat-message-user').getByText(text, { exact: true });
        const send = async (text: string) => {
            await page.getByRole('textbox', { name: 'Message' }).fill(text);
            await page.getByRole('button', { name: 'Send', exact: true }).click();
        };
        const createChat = async (title: string) => {
            const newChat = page.getByRole('button', { name: 'New', exact: true });
            await newChat.waitFor();
            if (await newChat.isEnabled()) {
                await newChat.click();
            }
            await page.getByRole('region', { name: 'New chat' }).waitFor();
            expect(await newChat.isDisabled()).to.be.true;
            expect(new URL(page.url()).hash).to.equal('#new');
            const [response] = await Promise.all([
                page.waitForResponse(r => r.request().method() === 'POST' && r.url() === discovery._links.threads.href),
                send(title)
            ]);
            expect(response.status()).to.equal(201);
            const thread = await response.json() as Thread;
            createdChats.push(thread._links.self);
            await chat(title).waitFor();
            await message(title).waitFor();
            await page.waitForURL(url => url.hash === '#thread=' + thread.thread_id);
            expect(await newChat.isEnabled()).to.be.true;
            return page.url();
        };

        const first = `Say hello to Alex ${randomUUID()}`;
        const second = `Say hello to Sam ${randomUUID()}`;
        const followUp = 'What is your favourite colour?';

        const firstUrl = await createChat(first);
        await messages.locator('.chat-message-assistant .chat-message-content').filter({ hasText: /\S/ })
            .first().waitFor();
        await send(followUp);
        await message(followUp).waitFor();

        const secondUrl = await createChat(second);
        expect(await message(first).count()).to.equal(0);

        await page.goBack();
        await message(first).waitFor();
        expect(page.url()).to.equal(firstUrl);
        await page.goForward();
        await message(second).waitFor();
        expect(page.url()).to.equal(secondUrl);

        await chat(first).click();
        await message(first).waitFor();
        await message(followUp).waitFor();
        expect(await message(second).count()).to.equal(0);

        await chat(second).click();
        await message(second).waitFor();
        expect(await message(followUp).count()).to.equal(0);

        await page.goto(firstUrl);
        await message(followUp).waitFor();
        await page.reload();
        await message(followUp).waitFor();
        expect(page.url()).to.equal(firstUrl);
        await chat(first).waitFor();
        await chat(second).waitFor();
    });
});

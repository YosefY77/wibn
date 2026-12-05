/*
 * Vencord, a modification for Discord's desktop app
 * Copyright (c) 2026 hiro
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

import "./HiroCard.css";

import { Card } from "@components/Card";
import { Heading } from "@components/Heading";
import { Paragraph } from "@components/Paragraph";

import hiroAvatar from "file://hiro.png?base64";

export function HiroCard() {
    return (
        <Card className="vc-hiro-card">
            <img
                src={`data:image/png;base64,${hiroAvatar}`}
                alt="hiro"
                className="vc-hiro-avatar"
            />
            <div className="vc-hiro-info">
                <Heading tag="h5" className="vc-hiro-name">
                    hiro
                    <span className="vc-hiro-badge">Owner</span>
                </Heading>
                <Paragraph className="vc-hiro-sub">
                    This build of Vencord is modded &amp; owned by{" "}
                    <span className="vc-hiro-highlight">hiro</span>
                </Paragraph>
            </div>
        </Card>
    );
}

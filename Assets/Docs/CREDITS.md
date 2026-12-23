---
title: "Credits"
subtitle: "Knee Rehabilitation VR: Beach Wave Game and Football Kick Game"
date: "December 2026"
---

Both games live in one Unity project (GP2). The beach game is the **BeachScene** scene and the football game is the **TrainingGround** scene. They share the main menu, the patient records, the sensor code and the SDKs.

# 1. People

Contributors recorded in the project's Git history:

| Name | Role |
|:--------------------------|:------------------------------------|
| Abdallah Daraghmeh | \_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_ |
| Sherry Azmi (SherryAzmi) | \_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_ |
| Shahrat Hassan | \_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_ |

- Supervisor: \_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_
- Doctor / physiotherapist: \_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_
- University / department: \_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_\_

# 2. AI assistance

- **Claude (Anthropic)** was used to help write code, shaders, documentation and this credits list. The Git history names Claude Opus 5.5, Claude Sonnet 5.5 and Claude Haiku 5.5 as co-authors, and Claude Sonnet 5.6 was also used.
- The **3D models** were made by the team in Blender with AI assistance.

# 3. Beach Wave Game

## 3.1 3D models (made by the team in Blender, with AI assistance)

| Asset | Contents |
|:------------------------|:--------------------------------------------|
| Coastal_Arena.fbx | Sand, sea, waves, palm trees, seagull, umbrella, chair, cooler box, sandcastle and other beach scenery |
| BeachPeople (8 models) | Dan, Leo, Nick, Omar, Sam, KidBen, KidMia, KidTim |

The extra sandcastles, ball and similar small objects are built in code from Unity's basic shapes.

## 3.2 Sounds from Pixabay

All three are used under the [Pixabay Content License](https://pixabay.com/service/license-summary/). The names below are the original download file names (uploader, title and Pixabay ID).

| File in project | Original Pixabay file | Use |
|:----------------------|:------------------------------------------------|:------------------|
| Atmosphere.mp3 | freesound_community-beach-ambiance-16328.mp3 | Beach ambience |
| birds.mp3 | dragon-studio-seagull-calls-339723.mp3 | Seagull calls |
| people and ato.mp3 | ifyouenjoylikeit-3_crowded-beach-571126.mp3 | Crowded beach |

## 3.3 Sounds generated in code

Clear chime, splash, safety alert, wave coming in and backwash. No audio files are used.

## 3.4 Visual effects

Custom shaders written for the project: Sand, Sea, ShoreWave, Grass and the shared noise helper (GP2Noise).

# 4. Football Kick Game

## 4.1 3D models and sky (made by the team in Blender, with AI assistance)

| Asset | Contents |
|:-------------------------|:--------------------------------------------|
| TrainingGround_Env.glb | Pitch, ball, goal and net, targets, fences, stands, dugouts, clubhouse, floodlights, corner flags, cones, bottles, trees, shrubs, hills and town buildings |
| SKY_TrainingGround.exr | Sky rendered in Blender |
| BeachPeople (8 models) | Reused as the spectators |

The models use plain materials; no downloaded image textures are included in the stadium file.

## 4.2 Sounds (all generated in code)

Crowd cheer and groan, stadium murmur, clapping, referee whistle, firework whoosh, bang and crackle, and background music. No recordings are used in this scene.

## 4.3 Visual effects

Fireworks (code and the Spark shader) and the ghost-leg guide (GhostLeg shader).

# 5. Shared by both games

- **User interface:** built in code with Unity UI, using Unity's built-in font (LegacyRuntime.ttf).
- **Interface sounds:** button click, toggle, countdown, "go", hold tone and ding, all generated in code.
- **Printable patient report:** uses the fonts already on the computer (Segoe UI, Arial).

# 6. Sensors and hardware

| Device | Use | Status |
|:----------------------|:---------------------------------------------|:-----------------|
| Meta Quest 3S headset | Display and head tracking | Used for testing |
| Quest controllers | Input and leg alignment | Used |
| Quest passthrough camera | AR check-up view for the doctor | Used |
| PC webcam | Knee, body and hand angles (KneeTracker) | Used |
| Keyboard and mouse | Doctor controls and leg simulator | Used |
| Printed QR code ("KNEE") | Places the bone overlay | Optional |
| Water spray device | Splash feedback | Planned; off by default, tested with a pretend device |
| Azure Kinect | Body tracking | Planned only; not used |

# 7. KneeTracker camera app

| Component | Use | Licence |
|:-------------------------|:---------------------|:--------------------------|
| Python 3.12 | Language | PSF License |
| rtmlib 0.0.16 (Tau-J) | Runs the pose models | Apache 2.0 |
| RTMPose, body (Halpe-26) and hand models (OpenMMLab) | Finds joints | Apache 2.0 |
| YOLOX-tiny person detector | Finds the person | Apache 2.0 |
| RTMDet-nano hand detector | Finds the hands | Apache 2.0 |
| ONNX Runtime 1.31.1 (Microsoft) | Model engine | MIT |
| OpenCV 4.11 (opencv-python) | Camera and drawing | Apache 2.0 (package: MIT) |
| NumPy | Calculations | BSD 3-Clause |
| PyInstaller | Builds the Windows app | GPL 2.0 with bundling exception |
| One Euro filter (Casiez, Roussel, Vogel, 2012) | Smooths the angles | Published method |

The pose models were trained on public datasets (including Body7, Human-Art, COCO and AI Challenger). Some of these datasets allow research use only, so check this before any commercial use.

# 8. Cloud (optional)

Cloudflare Workers, D1 database and Durable Objects, with the Wrangler tool. Nothing is sent unless a cloud settings file is added on the PC.

# 9. Engine, SDKs and packages

## 9.1 Engine and tools

- Unity 6 (6000.3.19f1), Unity Technologies
- Universal Render Pipeline 17.3.0
- Blender 5.2.2 LTS, Blender Foundation
- Git, Git LFS and GitHub
- Visual Studio and JetBrains Rider editor support

## 9.2 Meta packages (© Meta Platforms; Meta's SDK licence)

All-in-One SDK, Core SDK, Interaction SDK, Interaction SDK OVR, Audio SDK, Haptics SDK, Platform SDK and MR Utility Kit (all 209.0.0), and Voice SDK (85.0.1).

## 9.3 Unity packages (© Unity Technologies; Unity licences)

OpenXR Plugin 1.16.1, XR Plugin Management 4.5.4, XR Core Utilities 2.6.0, XR Hands 1.7.3, XR Legacy Input Helpers 2.1.13, Input System 1.19.0, Unity UI 2.0.0, TextMeshPro 5.0.0, AI Navigation 2.0.13, Timeline 1.8.12, Visual Scripting 1.9.11, Shader Graph 17.3.0, Render Pipeline Core 17.3.0, URP Config 17.0.3, Burst 1.8.30, Collections 2.6.8, Mathematics 1.3.3, Searcher 4.9.4, Test Framework 1.6.0, Performance Testing 3.5.0, Multiplayer Center 1.0.1, Unity Version Control 2.12.4, Unity Pipeline 1.0.1, and Unity's built-in engine modules.

## 9.4 Other packages

| Package | Licence |
|:------------------------------------------|:------------------------|
| Unity glTFast 6.20.0 (loads the stadium model) | Apache 2.0 |
| MCP for Unity (CoplayDev), editor tool | MIT |
| Newtonsoft Json | MIT (Unity package: Unity Companion License) |
| Mono.Cecil | MIT (Unity package: Unity Companion License) |
| NUnit (custom Unity build) | MIT (Unity package: Unity Package Distribution License) |

## 9.5 Template content

The Unity project template provided the TutorialInfo folder, the Readme asset and the default input actions file.

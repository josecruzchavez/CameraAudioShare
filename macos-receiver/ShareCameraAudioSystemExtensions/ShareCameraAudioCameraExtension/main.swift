//
//  main.swift
//  ShareCameraAudioCameraExtension
//
//  Created by Jose Cruz Chavez on 24/11/26.
//

import Foundation
import CoreMediaIO

let providerSource = CameraExtensionProviderSource(clientQueue: nil)
CMIOExtensionProvider.startService(provider: providerSource.provider)

CFRunLoopRun()
